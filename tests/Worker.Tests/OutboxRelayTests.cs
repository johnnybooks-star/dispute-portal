using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Text;
using System.Text.Json;
using DisputePortal.Contracts;
using DisputePortal.Contracts.Disputes;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.Tests;
using DisputePortal.Worker.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using static DisputePortal.Disputes.Infrastructure.Tests.TestDisputes;

namespace DisputePortal.Worker.Tests;

/// <summary>
/// The relay against a real outbox, connected as the relay's own least-privilege login. Leadership is one lock per
/// database and every round sees the whole outbox, so these tests run one at a time and each starts with it empty.
/// </summary>
[Collection(OutboxRelayGroup.Name)]
public sealed class OutboxRelayTests(PostgresDatabase database) : IAsyncLifetime, IDisposable
{
    private readonly ManualClock _clock = new(DateTimeOffset.UtcNow);
    private readonly RecordingPublisher _publisher = new();
    private readonly ServiceProvider _metrics = new ServiceCollection().AddMetrics().BuildServiceProvider();
    private readonly OutboxStore _store = new(database.RelayConnectionString);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        await database.ExecuteAsync("TRUNCATE disputes.outbox_messages", asOwner: true);

    public async ValueTask DisposeAsync() => await _store.DisposeAsync();

    public void Dispose() => _metrics.Dispose();

    [Fact]
    public async Task Every_waiting_message_is_sent_once_and_recorded_as_sent()
    {
        var first = await LodgeAsync();
        var second = await LodgeAsync();
        await using var lease = await LeadAsync();
        var relay = Relay();

        (await relay.RunOnceAsync(lease, Token)).Published.ShouldBe(2);
        (await relay.RunOnceAsync(lease, Token)).Published.ShouldBe(0, "nothing is sent twice once Kafka has confirmed it");

        _publisher.Published.Select(m => m.Key).ShouldBe([first.Id.ToString(), second.Id.ToString()], ignoreOrder: true);
        var sent = _publisher.Published.Single(m => m.Key == first.Id.ToString());
        sent.Id.ShouldBe(first.Events.Single().Id);
        sent.Topic.ShouldBe(DisputeEventTopics.V1);
        sent.MessageType.ShouldBe(DisputeEventTopics.V1MessageType);
        JsonSerializer.Deserialize<DisputeEventV1>(sent.Payload, ContractJson.Options)!.Reference.ShouldBe(first.Reference);
        (await PendingAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task A_message_is_sent_exactly_as_the_disputes_module_wrote_it()
    {
        // The bytes on the wire are the contract's own serialisation: same property order, no added spacing. A
        // database that normalised the JSON (jsonb does) would reorder and reformat it.
        var dispute = await LodgeAsync();
        await using var lease = await LeadAsync();

        await Relay().RunOnceAsync(lease, Token);

        var payload = Encoding.UTF8.GetString(_publisher.Published.Single(m => m.Key == dispute.Id.ToString()).Payload);
        var written = JsonSerializer.Serialize(
            JsonSerializer.Deserialize<DisputeEventV1>(payload, ContractJson.Options), ContractJson.Options);
        payload.ShouldBe(written);
    }

    [Fact]
    public async Task One_dispute_s_events_go_out_in_their_order_even_when_written_in_another()
    {
        // As EF Core can do within one save: the second event's row is written before the first's.
        var key = Guid.NewGuid().ToString();
        var second = await QueueRawAsync(key, keySequence: 2);
        var first = await QueueRawAsync(key, keySequence: 1);
        await using var lease = await LeadAsync();
        var relay = Relay();

        (await relay.RunOnceAsync(lease, Token)).Published.ShouldBe(1, "only the first is due until it has gone");
        (await relay.RunOnceAsync(lease, Token)).Published.ShouldBe(1);

        _publisher.Published.Select(m => m.Id).ShouldBe([first, second]);
    }

    [Fact]
    public async Task A_failed_message_is_tried_again_later_and_nothing_behind_it_for_that_dispute_overtakes_it()
    {
        var blocked = await LodgeAsync(hardship: true);
        var other = await LodgeAsync();
        var lodged = blocked.Events.Single(e => e.Sequence == 1).Id;
        _publisher.Refuse.Add(lodged);
        await using var lease = await LeadAsync();
        var relay = Relay();

        (await relay.RunOnceAsync(lease, Token)).Published.ShouldBe(1, "another dispute's event is not held up");
        _publisher.Published.ShouldHaveSingleItem().Key.ShouldBe(other.Id.ToString());
        (await StateAsync(lodged)).ShouldBe("pending:1:refused");

        // Kafka is back, but the retry delay has not passed: nothing for that dispute goes, not even its second event.
        _publisher.Refuse.Clear();
        (await relay.RunOnceAsync(lease, Token)).Published.ShouldBe(0);

        _clock.Advance(relay.RetryDelay(1));
        (await relay.RunOnceAsync(lease, Token)).Published.ShouldBe(1);
        (await relay.RunOnceAsync(lease, Token)).Published.ShouldBe(1);
        _publisher.Published.Where(m => m.Key == blocked.Id.ToString()).Select(m => m.Id)
            .ShouldBe(blocked.Events.OrderBy(e => e.Sequence).Select(e => e.Id));
    }

    [Fact]
    public async Task A_message_kafka_keeps_refusing_is_set_aside_after_the_last_attempt_and_the_rest_carry_on()
    {
        var dispute = await LodgeAsync(hardship: true);
        var poison = dispute.Events.Single(e => e.Sequence == 1).Id;
        _publisher.Refuse.Add(poison);
        await using var lease = await LeadAsync();
        var relay = Relay(new OutboxRelayOptions { MaxAttempts = 3 });

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            (await relay.RunOnceAsync(lease, Token)).Published.ShouldBe(0);
            _clock.Advance(relay.RetryDelay(attempt));
        }

        (await StateAsync(poison)).ShouldBe("failed:3:refused");
        (await relay.RunOnceAsync(lease, Token)).Published.ShouldBe(1, "the dispute's next event is no longer held up");
        _publisher.Published.ShouldHaveSingleItem().Id.ShouldBe(dispute.Events.Single(e => e.Sequence == 2).Id);
        (await _store.BacklogAsync(Token)).Failed.ShouldBe(1);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(9, 256)]
    [InlineData(10, 300)]
    [InlineData(500, 300)]
    public void The_wait_between_attempts_doubles_up_to_a_ceiling(int failedAttempts, int seconds) =>
        Relay().RetryDelay(failedAttempts).ShouldBe(TimeSpan.FromSeconds(seconds));

    [Fact]
    public async Task Only_one_relay_works_at_a_time_and_a_standby_takes_over_when_it_stops()
    {
        await using var standby = new OutboxStore(database.RelayConnectionString);

        var active = await LeadAsync();
        (await standby.TryLeadAsync(Token)).ShouldBeNull();

        await active.DisposeAsync();
        await using var takenOver = await standby.TryLeadAsync(Token);
        takenOver.ShouldNotBeNull("closing the active relay's connection must release the lock at once");
    }

    [Fact]
    public async Task A_relay_whose_connection_dies_loses_leadership_and_cannot_carry_on()
    {
        await LodgeAsync();
        await using var standby = new OutboxStore(database.RelayConnectionString);
        await using var active = await LeadAsync();

        // The database ends the active relay's session, as a network failure or a crashed process would.
        // A bigint advisory lock appears in pg_locks as its high and low 32 bits.
        await database.ExecuteAsync(
            $"""
            SELECT pg_terminate_backend(pid) FROM pg_locks
            WHERE locktype = 'advisory'
              AND classid = {OutboxStore.LeaderLockKey >> 32} AND objid = {OutboxStore.LeaderLockKey & 0xFFFFFFFF}
              AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
            """,
            asOwner: true);

        await Should.ThrowAsync<NpgsqlException>(() => Relay().RunOnceAsync(active, Token));
        await using var takenOver = await standby.TryLeadAsync(Token);
        takenOver.ShouldNotBeNull();
        _publisher.Published.ShouldBeEmpty();
    }

    [Fact]
    public async Task Sent_messages_are_removed_after_their_retention_and_waiting_or_failed_ones_never_are()
    {
        var sentLongAgo = (await LodgeAsync()).Events.Single().Id;
        var sentRecently = (await LodgeAsync()).Events.Single().Id;
        var waiting = (await LodgeAsync()).Events.Single().Id;
        var failed = (await LodgeAsync()).Events.Single().Id;
        await using var lease = await LeadAsync();
        _publisher.Refuse.Add(failed);
        _publisher.Unavailable = false;
        await Relay(new OutboxRelayOptions { MaxAttempts = 1 }).RunOnceAsync(lease, Token);
        await database.ExecuteAsync(
            """
            UPDATE disputes.outbox_messages SET published_at = NULL WHERE id = @waiting;
            UPDATE disputes.outbox_messages SET published_at = now() - interval '8 days' WHERE id = @old;
            UPDATE disputes.outbox_messages SET enqueued_at = now() - interval '9 days', failed_at = now() - interval '8 days' WHERE id = @failed;
            """,
            asOwner: true,
            new NpgsqlParameter("waiting", waiting), new NpgsqlParameter("old", sentLongAgo), new NpgsqlParameter("failed", failed));

        var removed = await lease.DeleteSentOlderThanAsync(TimeSpan.FromDays(7), Token);

        removed.ShouldBe(1);
        (await StateAsync(sentLongAgo)).ShouldBe("gone");
        (await StateAsync(sentRecently)).ShouldStartWith("published");
        (await StateAsync(waiting)).ShouldStartWith("pending");
        (await StateAsync(failed)).ShouldStartWith("failed");
    }

    [Fact]
    public async Task Kafka_down_for_hours_sets_nothing_aside_and_every_dispute_keeps_its_order()
    {
        var first = await LodgeAsync(hardship: true);
        var second = await LodgeAsync();
        await using var lease = await LeadAsync();
        var relay = Relay();
        _publisher.Unavailable = true;

        // Three hours of an outage, round after round, with the relay's own pauses in between.
        var outage = TimeSpan.Zero;
        while (outage < TimeSpan.FromHours(3))
        {
            var round = await relay.RunOnceAsync(lease, Token);
            round.KafkaUnavailable.ShouldBeTrue();
            var pause = relay.NextRoundDelay(round);
            _clock.Advance(pause);
            outage += pause;
        }

        (await StateAsync(first.Events.Single(e => e.Sequence == 1).Id)).ShouldBe("pending:0:", "an outage is not the message's fault");
        (await _store.BacklogAsync(Token)).Failed.ShouldBe(0);

        _publisher.Unavailable = false;
        while ((await relay.RunOnceAsync(lease, Token)).Published > 0)
        {
        }

        _publisher.Published.Where(m => m.Key == first.Id.ToString()).Select(m => m.Id)
            .ShouldBe(first.Events.OrderBy(e => e.Sequence).Select(e => e.Id));
        _publisher.Published.ShouldContain(m => m.Key == second.Id.ToString());
    }

    [Fact]
    public void While_kafka_is_unavailable_the_relay_waits_longer_each_round_and_goes_straight_on_when_it_is_back()
    {
        var relay = Relay();
        var down = new RoundResult(0, 0, KafkaUnavailable: true);

        relay.NextRoundDelay(down).ShouldBe(TimeSpan.FromSeconds(1));
        relay.NextRoundDelay(down).ShouldBe(TimeSpan.FromSeconds(2));
        relay.NextRoundDelay(down).ShouldBe(TimeSpan.FromSeconds(4));
        relay.NextRoundDelay(new RoundResult(5, 0, false)).ShouldBe(TimeSpan.Zero, "work waiting: carry straight on");
        relay.NextRoundDelay(down).ShouldBe(TimeSpan.FromSeconds(1), "a new outage starts the waits again");
        relay.NextRoundDelay(new RoundResult(0, 0, false)).ShouldBe(new OutboxRelayOptions().IdleDelay);
    }

    [Fact]
    public async Task The_trace_of_the_change_continues_through_the_published_message()
    {
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == OutboxTelemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);

        Dispute dispute;
        string traceId;
        using (var change = new Activity("lodge-dispute").SetIdFormat(ActivityIdFormat.W3C).Start())
        {
            traceId = change.TraceId.ToHexString();
            dispute = await LodgeAsync();
        }

        await using var lease = await LeadAsync();
        await Relay().RunOnceAsync(lease, Token);

        var traceParent = _publisher.Published.Single(m => m.Key == dispute.Id.ToString()).TraceParent;
        traceParent.ShouldNotBeNull();
        traceParent.Split('-')[1].ShouldBe(traceId, "the consumer continues the trace of the change, through the publish");
    }

    [Fact]
    public async Task The_backlog_is_measured_on_the_database_s_clock_and_any_instance_can_read_it()
    {
        await LodgeAsync();
        var waiting = (await LodgeAsync()).Events.Single().Id;
        await database.ExecuteAsync(
            "UPDATE disputes.outbox_messages SET enqueued_at = clock_timestamp() - interval '5 minutes' WHERE id = @id",
            asOwner: true, new NpgsqlParameter("id", waiting));

        // Another instance is the active relay; this one is a standby with a clock an hour behind.
        await using var active = await LeadAsync();
        await using var standby = new OutboxStore(database.RelayConnectionString);
        _clock.Advance(TimeSpan.FromHours(-1));

        var backlog = await standby.BacklogAsync(Token);

        backlog.Pending.ShouldBe(2);
        backlog.OldestPendingAge.ShouldBeGreaterThanOrEqualTo(TimeSpan.FromMinutes(5));
        backlog.Failed.ShouldBe(0);
    }

    private OutboxRelay Relay(OutboxRelayOptions? options = null) => new(
        _store,
        _publisher,
        new OutboxTelemetry(_metrics.GetRequiredService<IMeterFactory>()),
        Options.Create(options ?? new OutboxRelayOptions()),
        _clock,
        NullLogger<OutboxRelay>.Instance);

    private async Task<RelayLease> LeadAsync() =>
        await _store.TryLeadAsync(Token) ?? throw new InvalidOperationException("Another relay holds the lock.");

    /// <summary>Lodges a dispute through the disputes module, as the API would, which queues its events.</summary>
    private async Task<Dispute> LodgeAsync(bool hardship = false)
    {
        var dispute = New();
        if (hardship)
        {
            dispute.DeclareHardship(dispute.CreatedAt);
        }

        await using var context = database.CreateContext();
        context.Disputes.Add(dispute);
        await context.SaveChangesAsync(Token);
        return dispute;
    }

    /// <summary>Queues a message directly, as the owner, to control the order rows are written in.</summary>
    private async Task<Guid> QueueRawAsync(string key, int keySequence)
    {
        var id = Guid.CreateVersion7();
        await database.ExecuteAsync(
            """
            INSERT INTO disputes.outbox_messages (id, topic, message_key, key_sequence, message_type, payload, occurred_at)
            VALUES (@id, 'disputes.dispute-events.v1', @key, @sequence, 'dispute-event.v1', '{}', now())
            """,
            asOwner: true,
            new NpgsqlParameter("id", id),
            new NpgsqlParameter("key", key),
            new NpgsqlParameter("sequence", keySequence));
        return id;
    }

    private Task<long> PendingAsync() => database.ScalarAsync<long>(
        "SELECT count(*) FROM disputes.outbox_messages WHERE published_at IS NULL", asOwner: true);

    /// <summary>pending, published or failed; the attempts; and the last error's first word. "gone" once removed.</summary>
    private Task<string> StateAsync(Guid id) => database.ScalarAsync<string>(
        """
        SELECT coalesce((
            SELECT CASE WHEN published_at IS NOT NULL THEN 'published' WHEN failed_at IS NOT NULL THEN 'failed' ELSE 'pending' END
                || ':' || attempts || ':' || CASE WHEN last_error LIKE '%refused%' THEN 'refused' ELSE '' END
            FROM disputes.outbox_messages WHERE id = @id), 'gone')
        """,
        asOwner: true,
        new NpgsqlParameter("id", id));
}

/// <summary>Tests that take the relay's leader lock or empty the outbox run one at a time.</summary>
[CollectionDefinition(Name)]
public sealed class OutboxRelayGroup
{
    public const string Name = "Outbox relay";
}
