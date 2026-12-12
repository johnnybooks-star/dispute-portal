using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using DisputePortal.Contracts;
using DisputePortal.Contracts.Disputes;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.Tests;
using DisputePortal.Worker.Kafka;
using DisputePortal.Worker.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static DisputePortal.Disputes.Infrastructure.Tests.TestDisputes;

namespace DisputePortal.Worker.Tests;

/// <summary>
/// The whole path: the disputes module saves changes, the relay publishes them with the real Kafka publisher, and a
/// consumer reads them from the real topic, in order, exactly as the contract says.
/// </summary>
[Collection(OutboxRelayGroup.Name)]
public sealed class RelayToKafkaTests(PostgresDatabase database, KafkaBroker kafka) : IAsyncLifetime
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        await database.ExecuteAsync("TRUNCATE disputes.outbox_messages", asOwner: true);
        await kafka.CreateTopicAsync(DisputeEventTopics.V1);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_dispute_s_changes_reach_kafka_in_order_as_the_contract_describes()
    {
        var dispute = New();
        dispute.DeclareHardship(dispute.CreatedAt);
        await using (var context = database.CreateContext())
        {
            context.Disputes.Add(dispute);
            await context.SaveChangesAsync(Token);
        }

        await using (var context = database.CreateContext())
        {
            (await context.Disputes.SingleAsync(d => d.Id == dispute.Id, Token)).Claim(AgentLerato, Now);
            await context.SaveChangesAsync(Token);
        }

        await RelayUntilEmptyAsync();

        var received = kafka.ReadByKey(DisputeEventTopics.V1, dispute.Id.ToString(), 3, TimeSpan.FromSeconds(30));
        var events = received.Select(r => JsonSerializer.Deserialize<DisputeEventV1>(r.Message.Value, ContractJson.Options)!).ToList();

        events.Select(e => e.Sequence).ShouldBe([1, 2, 3]);
        events.Select(e => e.EventType).ShouldBe(
            [DisputeEventTypes.Submitted, DisputeEventTypes.HardshipDeclared, DisputeEventTypes.CaseClaimed]);
        events.ShouldAllBe(e => e.DisputeId == dispute.Id && e.Reference == dispute.Reference);
        events[2].Status.ShouldBe(nameof(DisputeStatus.InReview));
        received.Select(r => r.Partition.Value).Distinct().ShouldHaveSingleItem("one dispute's events share a partition");
        received.Select(r => Header(r.Message, DisputeEventTopics.MessageId))
            .ShouldBe(events.Select(e => e.EventId.ToString()), "the message id is the event id, for deduplication");
        received.ShouldAllBe(r => Header(r.Message, DisputeEventTopics.Type) == DisputeEventTopics.V1MessageType);
    }

    private async Task RelayUntilEmptyAsync()
    {
        using var metrics = new ServiceCollection().AddMetrics().BuildServiceProvider();
        await using var store = new OutboxStore(database.RelayConnectionString);
        using var publisher = new KafkaPublisher(
            Options.Create(new KafkaOptions { BootstrapServers = kafka.BootstrapServers }), new RecordingLifetime(), TimeProvider.System,
            NullLogger<KafkaPublisher>.Instance);
        var relay = new OutboxRelay(
            store, publisher, new OutboxTelemetry(metrics.GetRequiredService<IMeterFactory>()),
            Options.Create(new OutboxRelayOptions()), TimeProvider.System, NullLogger<OutboxRelay>.Instance);

        await using var lease = await store.TryLeadAsync(Token) ?? throw new InvalidOperationException("Another relay holds the lock.");
        for (var round = 0; round < 10 && (await relay.RunOnceAsync(lease, Token)).Published > 0; round++)
        {
        }
    }

    private static string? Header(Confluent.Kafka.Message<string, byte[]> message, string name) =>
        message.Headers.TryGetLastBytes(name, out var value) ? Encoding.UTF8.GetString(value) : null;
}
