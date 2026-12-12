using Confluent.Kafka;
using Confluent.Kafka.Admin;
using DisputePortal.Worker.Tests;
using Testcontainers.Kafka;

[assembly: AssemblyFixture(typeof(KafkaBroker))]

namespace DisputePortal.Worker.Tests;

/// <summary>
/// A real Kafka broker for the tests in this project.
/// </summary>
/// <remarks>
/// CI starts the same pinned image as docker compose, using Testcontainers. To run the tests without Docker, set
/// TEST_KAFKA_BOOTSTRAP to a broker you started yourself, for example localhost:9092. Tests use their own topics, or
/// filter by a key only they produce, so a shared broker is safe.
/// </remarks>
public sealed class KafkaBroker : IAsyncLifetime
{
    // The same image, pinned by digest, as docker-compose.yml.
    private const string Image =
        "apache/kafka:4.4.0@sha256:833b867a9585a141da455dc2b57431c65cbccb27f11c91f694444cca9f777e0f";

    private KafkaContainer? _container;

    public string BootstrapServers { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        BootstrapServers = Environment.GetEnvironmentVariable("TEST_KAFKA_BOOTSTRAP") ?? await StartContainerAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    /// <summary>Creates a topic unless it exists, with three partitions, like the real one.</summary>
    public async Task CreateTopicAsync(string topic, int? maxMessageBytes = null)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = BootstrapServers }).Build();
        var specification = new TopicSpecification { Name = topic, NumPartitions = 3, ReplicationFactor = 1 };
        if (maxMessageBytes is { } limit)
        {
            specification.Configs = new Dictionary<string, string> { ["max.message.bytes"] = limit.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        }

        try
        {
            await admin.CreateTopicsAsync([specification]);
        }
        catch (CreateTopicsException exception) when (exception.Results.All(r => r.Error.Code == ErrorCode.TopicAlreadyExists))
        {
        }
    }

    /// <summary>
    /// Reads a topic from the start until <paramref name="count"/> messages with the given key have arrived, or fails
    /// after <paramref name="timeout"/>.
    /// </summary>
    public List<ConsumeResult<string, byte[]>> ReadByKey(string topic, string key, int count, TimeSpan timeout)
    {
        using var consumer = new ConsumerBuilder<string, byte[]>(new ConsumerConfig
        {
            BootstrapServers = BootstrapServers,
            GroupId = $"worker-tests-{Guid.NewGuid():N}",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,
        }).Build();
        consumer.Subscribe(topic);

        var found = new List<ConsumeResult<string, byte[]>>();
        var deadline = DateTime.UtcNow + timeout;
        while (found.Count < count && DateTime.UtcNow < deadline)
        {
            if (consumer.Consume(TimeSpan.FromMilliseconds(250)) is { Message.Key: var messageKey } result && messageKey == key)
            {
                found.Add(result);
            }
        }

        consumer.Close();
        return found;
    }

    private async Task<string> StartContainerAsync()
    {
        _container = new KafkaBuilder(Image).Build();
        await _container.StartAsync();
        return _container.GetBootstrapAddress();
    }
}
