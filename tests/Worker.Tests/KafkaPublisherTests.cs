using System.Text;
using Confluent.Kafka;
using DisputePortal.Contracts.Disputes;
using DisputePortal.Worker.Kafka;
using DisputePortal.Worker.Outbox;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DisputePortal.Worker.Tests;

/// <summary>The Kafka publisher against a real broker: what arrives, and what happens when nothing can.</summary>
public sealed class KafkaPublisherTests(KafkaBroker kafka)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_message_arrives_with_its_key_bytes_and_headers()
    {
        var topic = $"worker-tests-{Guid.NewGuid():N}";
        await kafka.CreateTopicAsync(topic);
        using var publisher = Publisher(kafka.BootstrapServers);
        var message = new OutgoingMessage(
            Guid.CreateVersion7(), topic, "dispute-1", DisputeEventTopics.V1MessageType, Encoding.UTF8.GetBytes("{\"a\":1}"),
            "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01");

        await publisher.PublishAsync(message, Token);

        var received = kafka.ReadByKey(topic, "dispute-1", 1, TimeSpan.FromSeconds(30)).ShouldHaveSingleItem().Message;
        received.Value.ShouldBe(message.Payload);
        Header(received, DisputeEventTopics.Type).ShouldBe(DisputeEventTopics.V1MessageType);
        Header(received, DisputeEventTopics.MessageId).ShouldBe(message.Id.ToString());
        Header(received, DisputeEventTopics.TraceParent).ShouldBe(message.TraceParent);
    }

    [Fact]
    public async Task When_kafka_cannot_be_reached_publishing_fails_instead_of_waiting_forever()
    {
        // Port 1 on this machine has no broker. The attempt must fail within the delivery timeout, so the relay can
        // record it and try again later.
        using var publisher = Publisher("127.0.0.1:1", TimeSpan.FromSeconds(2));
        var started = DateTime.UtcNow;

        await Should.ThrowAsync<KafkaException>(() => publisher.PublishAsync(
            new OutgoingMessage(Guid.CreateVersion7(), "any-topic", "k", "t", [1], null), Token));

        (DateTime.UtcNow - started).ShouldBeLessThan(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public void Environment_settings_cannot_weaken_delivery_or_order()
    {
        var config = KafkaPublisher.ProducerConfigFor(new KafkaOptions
        {
            BootstrapServers = "kafka:9092",
            Settings = new() { ["acks"] = "0", ["enable.idempotence"] = "false", ["security.protocol"] = "SSL" },
        });

        config.Acks.ShouldBe(Acks.All);
        config.EnableIdempotence.ShouldBe(true);
        config.SecurityProtocol.ShouldBe(SecurityProtocol.Ssl, "other settings for the environment still apply");
    }

    private static KafkaPublisher Publisher(string bootstrapServers, TimeSpan? deliveryTimeout = null) => new(
        Options.Create(new KafkaOptions { BootstrapServers = bootstrapServers, DeliveryTimeout = deliveryTimeout ?? TimeSpan.FromSeconds(30) }),
        NullLogger<KafkaPublisher>.Instance);

    private static string? Header(Message<string, byte[]> message, string name) =>
        message.Headers.TryGetLastBytes(name, out var value) ? Encoding.UTF8.GetString(value) : null;
}
