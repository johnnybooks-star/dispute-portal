using System.Text;
using Confluent.Kafka;
using DisputePortal.Contracts.Disputes;
using DisputePortal.Worker.Outbox;
using Microsoft.Extensions.Options;

namespace DisputePortal.Worker.Kafka;

/// <summary>
/// Publishes outbox messages to Kafka. A message counts as sent only when every in-sync replica has it, and the
/// producer is idempotent, so its own retries never write a message twice or out of order.
/// </summary>
internal sealed partial class KafkaPublisher : IMessagePublisher, IDisposable
{
    private readonly IProducer<string, byte[]> _producer;

    public KafkaPublisher(IOptions<KafkaOptions> options, ILogger<KafkaPublisher> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        var config = ProducerConfigFor(options.Value);

        _producer = new ProducerBuilder<string, byte[]>(config)
            .SetErrorHandler((_, error) => LogKafkaError(logger, error.Code, error.Reason, error.IsFatal))
            .Build();
    }

    /// <summary>
    /// The producer settings: the environment's own (security, for example) first, then the ones that guarantee
    /// delivery and order, which configuration cannot override.
    /// </summary>
    public static ProducerConfig ProducerConfigFor(KafkaOptions kafka)
    {
        ArgumentNullException.ThrowIfNull(kafka);

        return new ProducerConfig(new Dictionary<string, string>(kafka.Settings))
        {
            BootstrapServers = kafka.BootstrapServers,
            ClientId = "disputes-outbox-relay",

            // All in-sync replicas must have the message, and the producer's own retries keep order and never
            // duplicate (idempotence allows up to five requests in flight without reordering).
            Acks = Acks.All,
            EnableIdempotence = true,
            MaxInFlight = 5,
            MessageTimeoutMs = (int)kafka.DeliveryTimeout.TotalMilliseconds,

            // A short wait lets messages from one round share a request without delaying anyone noticeably.
            LingerMs = 5,
            CompressionType = CompressionType.Zstd,
        };
    }

    public async Task PublishAsync(OutgoingMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var headers = new Headers
        {
            { DisputeEventTopics.Type, Encoding.UTF8.GetBytes(message.MessageType) },
            { DisputeEventTopics.MessageId, Encoding.UTF8.GetBytes(message.Id.ToString()) },
        };
        if (message.TraceParent is { } traceParent)
        {
            headers.Add(DisputeEventTopics.TraceParent, Encoding.UTF8.GetBytes(traceParent));
        }

        // Throws ProduceException when the broker refuses or the delivery timeout passes. The relay records it and
        // tries again later.
        var result = await _producer.ProduceAsync(
            message.Topic,
            new Message<string, byte[]> { Key = message.Key, Value = message.Payload, Headers = headers },
            cancellationToken);

        if (result.Status != PersistenceStatus.Persisted)
        {
            throw new KafkaException(new Error(ErrorCode.Local_Fail, $"The broker did not confirm the message ({result.Status})."));
        }
    }

    public void Dispose()
    {
        // Gives messages already handed to the producer a chance to be confirmed before the process exits. Any that
        // are not are still pending in the outbox and are sent again.
        _producer.Flush(TimeSpan.FromSeconds(10));
        _producer.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kafka reported {Code}: {Reason} (fatal: {IsFatal})")]
    private static partial void LogKafkaError(ILogger logger, ErrorCode code, string reason, bool isFatal);
}
