using System.Diagnostics;
using System.Text.Json;
using DisputePortal.Contracts;
using DisputePortal.Contracts.Disputes;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static DisputePortal.Disputes.Infrastructure.Tests.TestDisputes;

namespace DisputePortal.Disputes.Infrastructure.Tests;

/// <summary>
/// Every timeline event is queued for Kafka in the same transaction as the change that recorded it (ADR-0005): the
/// change and its event commit together or not at all, in the order they happened, and the message carries no
/// personal details.
/// </summary>
public sealed class OutboxTests(PostgresDatabase database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_timeline_event_is_queued_once_with_the_change_that_recorded_it()
    {
        var dispute = New();
        dispute.DeclareHardship(dispute.CreatedAt);
        await SaveNewAsync(dispute);

        var queued = await QueuedAsync(dispute.Id);

        queued.OrderBy(m => m.KeySequence).Select(m => m.Id).ShouldBe(dispute.Events.Select(e => e.Id));
        queued.ShouldAllBe(m => m.Topic == DisputeEventTopics.V1);
        queued.ShouldAllBe(m => m.MessageType == DisputeEventTopics.V1MessageType);
        queued.ShouldAllBe(m => m.Key == dispute.Id.ToString());
    }

    [Fact]
    public async Task Each_message_carries_its_place_in_the_dispute_s_order_across_several_saves()
    {
        var dispute = New();
        dispute.DeclareHardship(dispute.CreatedAt);
        await SaveNewAsync(dispute);
        await ChangeAsync(dispute.Id, d =>
        {
            d.Claim(AgentLerato, Now);
            d.RequestInformation(AgentLerato, "Do you have the till slip?", Policy, Now);
        });

        var queued = await QueuedAsync(dispute.Id);

        // Rows from one save are not necessarily inserted in the order they were added, so the order the relay
        // follows is the one stored with each message, and it matches the timeline.
        queued.OrderBy(m => m.KeySequence).Select(m => m.Event.Sequence).ShouldBe([1, 2, 3, 4]);
        queued.ShouldAllBe(m => m.KeySequence == m.Event.Sequence);
        queued.Where(m => m.Event.Sequence >= 3).Min(m => m.Position)
            .ShouldBeGreaterThan(queued.Where(m => m.Event.Sequence <= 2).Max(m => m.Position), "a later save is always queued after an earlier one");
    }

    [Fact]
    public async Task The_message_says_what_happened_and_where_the_dispute_now_stands()
    {
        var dispute = New();
        await SaveNewAsync(dispute);
        await ChangeAsync(dispute.Id, d => d.Claim(AgentLerato, Now));

        var claimed = (await QueuedAsync(dispute.Id)).Last().Event;

        claimed.EventType.ShouldBe(DisputeEventTypes.CaseClaimed);
        claimed.DisputeId.ShouldBe(dispute.Id);
        claimed.Reference.ShouldBe(dispute.Reference);
        claimed.CustomerId.ShouldBe(dispute.CustomerId);
        claimed.Sequence.ShouldBe(2);
        claimed.Status.ShouldBe(nameof(DisputeStatus.InReview));
        claimed.Outcome.ShouldBeNull();
        claimed.ResolutionDueAt.ShouldBe(dispute.SlaDueAt);
        claimed.ClientTitle.ShouldBe(ClientWording.EventTitle(DisputeEventTypes.CaseClaimed));
        claimed.Channel.ShouldBe(nameof(ContactChannel.Workbench));
        claimed.OccurredAt.ShouldBe(Now, TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Times_in_a_message_are_in_utc_as_the_contract_says()
    {
        // The domain keeps South African time (UTC+2). Other systems read the message, so its times are in UTC.
        var dispute = New();
        await SaveNewAsync(dispute);

        var payload = (await QueuedAsync(dispute.Id)).Single().Payload;

        using var json = JsonDocument.Parse(payload);
        json.RootElement.GetProperty("occurredAt").GetString().ShouldEndWith("+00:00");
        json.RootElement.GetProperty("resolutionDueAt").GetString().ShouldEndWith("+00:00");
    }

    [Fact]
    public async Task A_change_that_fails_to_save_queues_nothing()
    {
        var dispute = New();
        await SaveNewAsync(dispute);

        // Two people load the same version; the second save loses the version check and must leave no message.
        await using var first = database.CreateContext();
        await using var second = database.CreateContext();
        var mine = await first.Disputes.SingleAsync(d => d.Id == dispute.Id, Token);
        var theirs = await second.Disputes.SingleAsync(d => d.Id == dispute.Id, Token);
        mine.Claim(AgentLerato, Now);
        theirs.Withdraw(Now);
        await first.SaveChangesAsync(Token);
        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync(Token));

        (await QueuedAsync(dispute.Id)).Select(m => m.Event.EventType)
            .ShouldBe([DisputeEventTypes.Submitted, DisputeEventTypes.CaseClaimed]);
    }

    [Fact]
    public async Task Messages_carry_no_amounts_merchants_card_digits_or_anything_a_person_wrote()
    {
        const string Question = "Distinctive question about the till slip";
        const string Answer = "Distinctive answer with my cellphone number 082 555 0100";
        var dispute = New(cents: 13_579);
        await SaveNewAsync(dispute);
        await ChangeAsync(dispute.Id, d =>
        {
            d.Claim(AgentLerato, Now);
            d.RequestInformation(AgentLerato, Question, Policy, Now);
        });
        await ChangeAsync(dispute.Id, d => d.ProvideInformation(Answer, Now));

        var payloads = (await QueuedAsync(dispute.Id)).Select(m => m.Payload).ToList();

        payloads.Count.ShouldBe(4);
        foreach (var forbidden in new[]
        {
            dispute.Description, dispute.Transaction.MerchantName!, dispute.Transaction.CardLast4!, "13579", "135.79",
            dispute.Transaction.TransactionId, dispute.AccountId, Question, Answer, "082 555 0100",
        })
        {
            payloads.ShouldAllBe(payload => !payload.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public async Task The_trace_of_the_change_is_kept_so_it_continues_in_kafka()
    {
        using var activity = new Activity("lodge-dispute").SetIdFormat(ActivityIdFormat.W3C).Start();
        var dispute = New();
        await SaveNewAsync(dispute);
        activity.Stop();

        (await QueuedAsync(dispute.Id)).Single().TraceParent.ShouldBe(activity.Id);
    }

    [Fact]
    public async Task A_message_waits_unpublished_until_the_relay_records_its_delivery()
    {
        var dispute = New();
        await SaveNewAsync(dispute);

        var state = await database.ScalarAsync<string>(
            "SELECT coalesce(published_at::text, 'pending') || ':' || attempts FROM disputes.outbox_messages WHERE id = @id",
            asOwner: true,
            new NpgsqlParameter("id", dispute.Events.Single().Id));

        state.ShouldBe("pending:0");
    }

    private async Task SaveNewAsync(Dispute dispute)
    {
        await using var context = database.CreateContext();
        context.Disputes.Add(dispute);
        await context.SaveChangesAsync(Token);
    }

    private async Task ChangeAsync(Guid disputeId, Action<Dispute> change)
    {
        await using var context = database.CreateContext();
        change(await context.Disputes.SingleAsync(d => d.Id == disputeId, Token));
        await context.SaveChangesAsync(Token);
    }

    /// <summary>The dispute's queued messages, in the order the relay will send them. Read as the owner.</summary>
    private async Task<List<Queued>> QueuedAsync(Guid disputeId)
    {
        await using var connection = new NpgsqlConnection(database.OwnerConnectionString);
        await connection.OpenAsync(Token);
        await using var command = new NpgsqlCommand(
            """
            SELECT position, id, topic, message_key, key_sequence, message_type, payload::text, trace_parent
            FROM disputes.outbox_messages
            WHERE message_key = @key
            ORDER BY position
            """,
            connection);
        command.Parameters.AddWithValue("key", disputeId.ToString());

        var queued = new List<Queued>();
        await using var reader = await command.ExecuteReaderAsync(Token);
        while (await reader.ReadAsync(Token))
        {
            queued.Add(new Queued(
                reader.GetInt64(0),
                reader.GetGuid(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7)));
        }

        return queued;
    }

    private sealed record Queued(
        long Position, Guid Id, string Topic, string Key, int KeySequence, string MessageType, string Payload, string? TraceParent)
    {
        public DisputeEventV1 Event => JsonSerializer.Deserialize<DisputeEventV1>(Payload, ContractJson.Options)!;
    }
}
