using System.Collections.Concurrent;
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
    /// <summary>Refusals that are about the message itself; anything else is Kafka being unavailable or misconfigured.</summary>
    private static readonly HashSet<ErrorCode> MessageFaults =
    [
        ErrorCode.MsgSizeTooLarge,
        ErrorCode.InvalidMsgSize,
        ErrorCode.InvalidMsg,
        ErrorCode.InvalidRecord,
        ErrorCode.RecordListTooLarge,
        ErrorCode.PolicyViolation,
        ErrorCode.Local_BadMsg,
        ErrorCode.Local_KeySerialization,
        ErrorCode.Local_ValueSerialization,
    ];

    // librdkafka reports a lost connection again and again while it lasts. Each kind is logged at most once a minute.
    private static readonly TimeSpan RepeatedErrorInterval = TimeSpan.FromMinutes(1);

    private readonly IProducer<string, byte[]> _producer;
    private readonly IHostApplicationLifetime _lifetime;
    private readonly TimeProvider _clock;
    private readonly ILogger<KafkaPublisher> _logger;
    private readonly ConcurrentDictionary<ErrorCode, DateTimeOffset> _lastLogged = new();

    public KafkaPublisher(
        IOptions<KafkaOptions> options, IHostApplicationLifetime lifetime, TimeProvider clock, ILogger<KafkaPublisher> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _lifetime = lifetime;
        _clock = clock;
        _logger = logger;
        _producer = new ProducerBuilder<string, byte[]>(ProducerConfigFor(options.Value))
            .SetErrorHandler((_, error) => HandleError(error))
            .Build();
    }

    /// <summary>
    /// The producer settings: the environment's security settings first, then the ones that guarantee delivery,
    /// order and partitioning, which configuration cannot override.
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

            // The same partition for the same key as Kafka's Java clients, so a JVM producer or stream job agrees on
            // where one dispute's events live.
            Partitioner = Confluent.Kafka.Partitioner.Murmur2Random,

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

        DeliveryResult<string, byte[]> result;
        try
        {
            result = await _producer.ProduceAsync(
                message.Topic,
                new Message<string, byte[]> { Key = message.Key, Value = message.Payload, Headers = headers },
                cancellationToken);
        }
        catch (ProduceException<string, byte[]> exception) when (MessageFaults.Contains(exception.Error.Code))
        {
            throw new MessageRejectedException($"Kafka refused the message: {exception.Error.Code}: {exception.Error.Reason}", exception);
        }

        if (result.Status != PersistenceStatus.Persisted)
        {
            throw new KafkaException(new Error(ErrorCode.Local_Fail, $"The broker did not confirm the message ({result.Status})."));
        }
    }

    /// <summary>
    /// Errors librdkafka reports outside any one message. A fatal error leaves the producer unable to send anything
    /// for the rest of its life, so the worker stops and the orchestrator starts a fresh one; messages wait meanwhile.
    /// </summary>
    internal void HandleError(Error error)
    {
        ArgumentNullException.ThrowIfNull(error);

        if (error.IsFatal)
        {
            LogFatal(_logger, error.Code, error.Reason);
            _lifetime.StopApplication();
            return;
        }

        var now = _clock.GetUtcNow();
        var last = _lastLogged.GetOrAdd(error.Code, DateTimeOffset.MinValue);
        if (now - last >= RepeatedErrorInterval && _lastLogged.TryUpdate(error.Code, now, last))
        {
            LogKafkaError(_logger, error.Code, error.Reason);
        }
    }

    public void Dispose()
    {
        // Gives messages already handed to the producer a chance to be confirmed before the process exits. Any that
        // are not are still pending in the outbox and are sent again.
        _producer.Flush(TimeSpan.FromSeconds(10));
        _producer.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Kafka reported {Code}: {Reason} (repeats of this error are logged at most once a minute)")]
    private static partial void LogKafkaError(ILogger logger, ErrorCode code, string reason);

    [LoggerMessage(Level = LogLevel.Critical, Message = "The Kafka producer failed for good ({Code}: {Reason}); stopping the worker so it is restarted")]
    private static partial void LogFatal(ILogger logger, ErrorCode code, string reason);
}
