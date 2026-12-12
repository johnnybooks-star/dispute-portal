using System.Globalization;
using System.Text;
using Confluent.Kafka;
using Microsoft.Extensions.Options;

namespace DisputePortal.Notifications.Kafka;

/// <summary>
/// Keeps messages this service cannot read, on a topic of their own, exactly as they arrived plus where they came from
/// and why. An operator can inspect them and, once the reader is fixed, send them back to the main topic.
/// </summary>
internal sealed class DeadLetterPublisher : IDisposable
{
    public const string ReasonHeader = "dead-letter-reason";
    public const string SourceHeader = "dead-letter-source";

    private readonly IProducer<string?, byte[]> _producer;
    private readonly string _topic;

    public DeadLetterPublisher(IOptions<ConsumerOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var kafka = options.Value;
        _topic = kafka.DeadLetterTopic;
        _producer = new ProducerBuilder<string?, byte[]>(new ProducerConfig(new Dictionary<string, string>(kafka.Settings))
        {
            BootstrapServers = kafka.BootstrapServers,
            ClientId = "notifications-dead-letters",
            Acks = Acks.All,
            EnableIdempotence = true,
        }).Build();
    }

    /// <summary>Completes once Kafka has the message. Throws if it does not; the caller tries again and does not move on.</summary>
    public async Task PublishAsync(ConsumeResult<string?, byte[]> original, string reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(original);

        var headers = new Headers();
        foreach (var header in original.Message.Headers ?? [])
        {
            headers.Add(header.Key, header.GetValueBytes());
        }

        headers.Add(ReasonHeader, Encoding.UTF8.GetBytes(reason));
        headers.Add(SourceHeader, Encoding.UTF8.GetBytes(string.Create(
            CultureInfo.InvariantCulture, $"{original.Topic}/{original.Partition.Value}/{original.Offset.Value}")));

        await _producer.ProduceAsync(
            _topic,
            new Message<string?, byte[]> { Key = original.Message.Key, Value = original.Message.Value, Headers = headers },
            cancellationToken);
    }

    public void Dispose()
    {
        _producer.Flush(TimeSpan.FromSeconds(10));
        _producer.Dispose();
    }
}
