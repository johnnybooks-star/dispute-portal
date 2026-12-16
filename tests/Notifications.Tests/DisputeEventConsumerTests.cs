using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using DisputePortal.Contracts;
using DisputePortal.Contracts.Disputes;
using DisputePortal.Notifications.Kafka;
using DisputePortal.Notifications.Messages;
using DisputePortal.Notifications.Persistence;
using DisputePortal.Worker.Tests;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using static DisputePortal.Notifications.Tests.NotificationTemplateTests;

namespace DisputePortal.Notifications.Tests;

/// <summary>
/// The consumer against a real Kafka and database. Each test has its own topic and consumer group, so tests can share
/// the broker.
/// </summary>
public sealed class DisputeEventConsumerTests(NotificationsDatabase database, KafkaBroker kafka)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly string _topic = $"notifications-tests-{Guid.NewGuid():N}";
    private readonly string _group = $"notifications-tests-{Guid.NewGuid():N}";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Events_from_kafka_become_messages_once_even_when_delivered_twice()
    {
        var disputeId = Guid.CreateVersion7();
        var lodged = Event("DisputeSubmitted", sequence: 1, disputeId: disputeId);
        await kafka.CreateTopicAsync(_topic);
        await ProduceAsync(lodged);
        await ProduceAsync(lodged);
        await ProduceAsync(Event("HardshipDeclared", sequence: 2, disputeId: disputeId));

        await using (var running = await StartConsumerAsync(database.AppConnectionString))
        {
            await WaitUntilAsync(async () => await HandledAsync(disputeId) == 2);
        }

        (await SentAsync(lodged.EventId)).ShouldBe(2, "one SMS and one push, once");
        (await CommittedAsync()).ShouldBe(3, "every message was committed, the repeat included");
    }

    [Fact]
    public async Task An_unreadable_message_is_kept_on_the_dead_letter_topic_and_the_rest_carry_on()
    {
        var disputeId = Guid.CreateVersion7();
        await kafka.CreateTopicAsync(_topic);
        await kafka.CreateTopicAsync(_topic + ".notifications-dlq");
        await ProduceRawAsync(disputeId.ToString(), Encoding.UTF8.GetBytes("not an event"), messageType: null);
        await ProduceAsync(Event("DisputeSubmitted", sequence: 1, disputeId: disputeId));

        await using (var running = await StartConsumerAsync(database.AppConnectionString))
        {
            await WaitUntilAsync(async () => await HandledAsync(disputeId) == 1);
        }

        var kept = kafka.ReadByKey(_topic + ".notifications-dlq", disputeId.ToString(), 1, Patience).ShouldHaveSingleItem().Message;
        Encoding.UTF8.GetString(kept.Value).ShouldBe("not an event");
        Header(kept, DeadLetterPublisher.ReasonHeader).ShouldNotBeNull().ShouldContain("Unknown message type");
        Header(kept, DeadLetterPublisher.SourceHeader).ShouldNotBeNull().ShouldStartWith($"{_topic}/");
        (await CommittedAsync()).ShouldBe(2);
    }

    [Fact]
    public async Task Nothing_is_committed_or_skipped_while_the_database_is_unavailable()
    {
        var disputeId = Guid.CreateVersion7();
        await kafka.CreateTopicAsync(_topic);
        await ProduceAsync(Event("DisputeSubmitted", sequence: 1, disputeId: disputeId));

        // A consumer that cannot reach its database keeps trying the same message and commits nothing.
        var unreachable = new NpgsqlConnectionStringBuilder(database.AppConnectionString) { Password = "wrong" }.ConnectionString;
        await using (var failing = await StartConsumerAsync(unreachable))
        {
            await Task.Delay(TimeSpan.FromSeconds(8), Token);
        }

        (await CommittedAsync()).ShouldBe(0);
        (await HandledAsync(disputeId)).ShouldBe(0);

        // Once the database is back, the next consumer in the group picks the same message up.
        await using (var recovered = await StartConsumerAsync(database.AppConnectionString))
        {
            await WaitUntilAsync(async () => await HandledAsync(disputeId) == 1);
        }

        (await CommittedAsync()).ShouldBe(1);
    }

    [Fact]
    public async Task A_long_database_outage_does_not_push_the_consumer_out_of_its_group()
    {
        // Kafka removes a consumer that stops asking for messages for longer than max.poll.interval.ms (five minutes
        // by default; ten seconds here, so the test is quick). Waiting between attempts must not stop it asking,
        // or a long outage turns into rebalances on top of the outage.
        var disputeId = Guid.CreateVersion7();
        await kafka.CreateTopicAsync(_topic);
        await ProduceAsync(Event("DisputeSubmitted", sequence: 1, disputeId: disputeId));
        var unreachable = new NpgsqlConnectionStringBuilder(database.AppConnectionString) { Password = "wrong" }.ConnectionString;

        await using (var failing = await StartConsumerAsync(unreachable, ("session.timeout.ms", "6000"), ("max.poll.interval.ms", "10000")))
        {
            await Task.Delay(TimeSpan.FromSeconds(25), Token);

            (await GroupMembersAsync()).ShouldBe(1, "the consumer was removed from its group while it waited");
        }

        (await CommittedAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task A_topic_that_appears_after_the_service_starts_is_picked_up()
    {
        // In a fresh environment the service can start before the topic is created. Kafka reports the missing topic as
        // an error; the consumer must keep waiting for it, not stop.
        var disputeId = Guid.CreateVersion7();

        await using (var running = await StartConsumerAsync(database.AppConnectionString))
        {
            await Task.Delay(TimeSpan.FromSeconds(3), Token);
            await kafka.CreateTopicAsync(_topic);
            await ProduceAsync(Event("DisputeSubmitted", sequence: 1, disputeId: disputeId));

            await WaitUntilAsync(async () => await HandledAsync(disputeId) == 1);
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(6, 32)]
    [InlineData(7, 60)]
    [InlineData(100, 60)]
    public void The_wait_between_attempts_doubles_up_to_a_minute(int failures, int seconds) =>
        DisputeEventConsumer.RetryDelay(failures).ShouldBe(TimeSpan.FromSeconds(seconds));

    private async Task<RunningConsumer> StartConsumerAsync(string connectionString, params (string Key, string Value)[] settings)
    {
        var services = new ServiceCollection()
            .AddLogging()
            .AddMetrics()
            .AddSingleton(TimeProvider.System)
            .AddScoped<DisputeEventHandler>()
            .AddNotificationsPersistence(connectionString)
            .BuildServiceProvider();
        var options = Options.Create(new ConsumerOptions
        {
            BootstrapServers = kafka.BootstrapServers,
            GroupId = _group,
            Topic = _topic,
            DeadLetterTopic = _topic + ".notifications-dlq",

            // Test timings only. Configuration cannot set these: the options allow security settings alone.
            Settings = settings.ToDictionary(setting => setting.Key, setting => setting.Value),
        });
        var deadLetters = new DeadLetterPublisher(options);
        var consumer = new DisputeEventConsumer(
            services.GetRequiredService<IServiceScopeFactory>(),
            deadLetters,
            new NotificationsTelemetry(services.GetRequiredService<IMeterFactory>(), TimeProvider.System),
            options,
            TimeProvider.System,
            NullLogger<DisputeEventConsumer>.Instance);
        await consumer.StartAsync(Token);
        return new RunningConsumer(consumer, deadLetters, services);
    }

    private Task ProduceAsync(DisputeEventV1 dispute) => ProduceRawAsync(
        dispute.DisputeId.ToString(), JsonSerializer.SerializeToUtf8Bytes(dispute, ContractJson.Options), DisputeEventTopics.V1MessageType);

    private async Task ProduceRawAsync(string key, byte[] value, string? messageType)
    {
        using var producer = new ProducerBuilder<string, byte[]>(new ProducerConfig { BootstrapServers = kafka.BootstrapServers }).Build();
        var headers = new Headers();
        if (messageType is not null)
        {
            headers.Add(DisputeEventTopics.Type, Encoding.UTF8.GetBytes(messageType));
        }

        await producer.ProduceAsync(_topic, new Message<string, byte[]> { Key = key, Value = value, Headers = headers }, Token);
    }

    /// <summary>The sum of committed offsets across the topic's partitions: how many messages the group has finished.</summary>
    private async Task<long> CommittedAsync()
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = kafka.BootstrapServers }).Build();
        var groups = await admin.ListConsumerGroupOffsetsAsync([new ConsumerGroupTopicPartitions(_group, null)]);
        return groups.Single().Partitions.Where(p => p.Topic == _topic && p.Offset.Value >= 0).Sum(p => p.Offset.Value);
    }

    private async Task<int> GroupMembersAsync()
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = kafka.BootstrapServers }).Build();
        var groups = await admin.DescribeConsumerGroupsAsync([_group]);
        return groups.ConsumerGroupDescriptions.Single().Members.Count;
    }

    private async Task<int> HandledAsync(Guid disputeId)
    {
        await using var db = database.CreateContext();
        return await db.ProcessedMessages.CountAsync(m => m.DisputeId == disputeId, Token);
    }

    private async Task<int> SentAsync(Guid eventId)
    {
        await using var db = database.CreateContext();
        return await db.Notifications.CountAsync(n => n.MessageId == eventId, Token);
    }

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (!await condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "the consumer did not get there in time");
            await Task.Delay(200, Token);
        }
    }

    private static string? Header(Message<string, byte[]> message, string name) =>
        message.Headers.TryGetLastBytes(name, out var value) ? Encoding.UTF8.GetString(value) : null;

    /// <summary>A started consumer, stopped and cleaned up when disposed so its group membership ends at once.</summary>
    private sealed class RunningConsumer(DisputeEventConsumer consumer, DeadLetterPublisher deadLetters, ServiceProvider services) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await consumer.StopAsync(CancellationToken.None);
            consumer.Dispose();
            deadLetters.Dispose();
            await services.DisposeAsync();
        }
    }
}
