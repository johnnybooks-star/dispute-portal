using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static DisputePortal.Disputes.Infrastructure.Tests.TestDisputes;

namespace DisputePortal.Disputes.Infrastructure.Tests;

/// <summary>Disputes and their timelines as stored by the application's least-privilege login.</summary>
public sealed class DisputeStorageTests(PostgresDatabase database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_dispute_and_its_timeline_come_back_exactly_as_they_were_saved()
    {
        var dispute = New();
        await SaveNewAsync(dispute);

        await using var context = database.CreateContext();
        var loaded = await context.Disputes.Include(d => d.Events).SingleAsync(d => d.Id == dispute.Id, Token);

        loaded.Reference.ShouldBe(dispute.Reference);
        loaded.CustomerId.ShouldBe(dispute.CustomerId);
        loaded.Status.ShouldBe(DisputeStatus.Submitted);
        loaded.Reason.ShouldBe(DisputeReason.DuplicateCharge);
        loaded.DisputedAmount.ShouldBe(Money.Zar(25_000));
        loaded.Transaction.ShouldBe(dispute.Transaction);
        loaded.SlaDueAt.ShouldBe(dispute.SlaDueAt);
        loaded.CreatedAt.ShouldBe(dispute.CreatedAt);
        loaded.Version.ShouldBe(dispute.Version);
        loaded.Events.Count.ShouldBe(1);
        loaded.Events[0].Type.ShouldBe(DisputeEventTypes.Submitted);
        // jsonb stores object keys in its own order, so compare the details as a set.
        loaded.Events[0].Data.OrderBy(p => p.Key).ShouldBe(dispute.Events[0].Data.OrderBy(p => p.Key));
    }

    [Fact]
    public async Task Every_channel_and_the_hardship_priority_are_stored_and_read_back()
    {
        // One case across every channel: lodged by phone, hardship declared in chat and withdrawn online, worked in the
        // workbench, answered in a branch, and closed by the resolution saga. The database's channel check must accept
        // every channel the domain knows.
        var now = Now;
        var dispute = New(at: now, contact: ClientContact.ThroughConsultant(ContactChannel.CallCentre, ConsultantThandi));
        dispute.DeclareHardship(now.AddMinutes(1), ClientContact.ThroughConsultant(ContactChannel.Chat, ConsultantThandi));
        dispute.RemoveHardship(now.AddMinutes(2));
        dispute.DeclareHardship(now.AddMinutes(3));
        dispute.Claim(AgentLerato, now.AddMinutes(4));
        dispute.RequestInformation(AgentLerato, "Do you have the till slip?", Policy, now.AddMinutes(5));
        dispute.ProvideInformation("Shown at the branch.", now.AddMinutes(6), ClientContact.ThroughConsultant(ContactChannel.Branch, ConsultantThandi));
        dispute.Uphold(AgentLerato, Policy, now.AddMinutes(7));
        dispute.CompleteResolution(DisputeOutcome.Refunded, now.AddMinutes(8));
        await SaveNewAsync(dispute);

        await using var context = database.CreateContext();
        var loaded = await context.Disputes.Include(d => d.Events).SingleAsync(d => d.Id == dispute.Id, Token);

        loaded.Events.Select(e => e.Channel).Distinct().ShouldBe(Enum.GetValues<ContactChannel>(), ignoreOrder: true);
        loaded.Events.OrderBy(e => e.OccurredAt).Select(e => e.Channel).ShouldBe(dispute.Events.Select(e => e.Channel));
        loaded.Priority.ShouldBe(DisputePriority.High);
        loaded.HardshipDeclaredAt.ShouldBe(now.AddMinutes(3));
    }

    [Fact]
    public async Task Events_recorded_at_the_same_moment_come_back_in_the_order_they_happened()
    {
        // Lodged and marked urgent in the same instant, then claimed and asked a question in another: the timeline
        // must read back in the order the steps were taken, whatever order the database returns rows in.
        var dispute = New(at: Now);
        dispute.DeclareHardship(Now);
        dispute.Claim(AgentLerato, Now.AddMinutes(1));
        dispute.RequestInformation(AgentLerato, "Do you have the till slip?", Policy, Now.AddMinutes(1));
        await SaveNewAsync(dispute);

        await using var context = database.CreateContext();
        var loaded = await context.Disputes.Include(d => d.Events).SingleAsync(d => d.Id == dispute.Id, Token);
        loaded.Events.OrderBy(e => e.Sequence).Select(e => e.Type).ShouldBe(dispute.Events.Select(e => e.Type));
        loaded.TimelineLength.ShouldBe(4);

        // The audit chain follows the same order: each record's position is its event's number.
        var positions = await context.AuditRecords.Where(r => r.EntityId == dispute.Id)
            .Select(r => new { r.Position, EventId = r.Data["eventId"] }).ToListAsync(Token);
        positions.ShouldAllBe(p => loaded.Events.Single(e => e.Id.ToString() == p.EventId).Sequence == p.Position);
    }

    [Fact]
    public async Task South_african_times_are_stored_as_the_same_moment_in_utc()
    {
        // The resolution date is calculated in South African time (+02:00). PostgreSQL keeps the moment, not the offset.
        var dispute = New();
        dispute.SlaDueAt.Offset.ShouldBe(SouthAfricanCalendar.Offset);
        await SaveNewAsync(dispute);

        await using var context = database.CreateContext();
        var loaded = await context.Disputes.SingleAsync(d => d.Id == dispute.Id, Token);

        loaded.SlaDueAt.ShouldBe(dispute.SlaDueAt);
        loaded.SlaDueAt.Offset.ShouldBe(TimeSpan.Zero);
    }

    [Fact]
    public async Task References_come_from_a_database_sequence_shared_by_every_instance()
    {
        await using var context = database.CreateContext();
        var now = new DateTimeOffset(2026, 12, 31, 23, 30, 0, SouthAfricanCalendar.Offset);

        var first = await DisputeReferences.NextAsync(context, now, Token);
        var second = await DisputeReferences.NextAsync(context, now, Token);

        first.ShouldMatch(@"^DSP-2026-\d{6}$");
        int.Parse(second[^6..], System.Globalization.CultureInfo.InvariantCulture)
            .ShouldBe(int.Parse(first[^6..], System.Globalization.CultureInfo.InvariantCulture) + 1);
    }

    [Fact]
    public async Task A_second_open_dispute_on_the_same_transaction_is_refused_by_the_database()
    {
        // The application checks first for a friendly message, but two simultaneous submissions can both pass that
        // check. Only one can pass the unique index.
        var transactionId = NewTransactionId();
        await SaveNewAsync(New(transactionId));

        var refused = await Should.ThrowAsync<DbUpdateException>(() => SaveNewAsync(New(transactionId)));

        var postgres = refused.InnerException.ShouldBeOfType<PostgresException>();
        postgres.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
        postgres.ConstraintName.ShouldBe("ux_disputes_open_per_client_transaction");
    }

    [Fact]
    public async Task Two_clients_whose_transactions_share_an_id_can_each_have_an_open_dispute()
    {
        // Core banking ids are only promised unique for one client's accounts. One client's open dispute must never
        // block another's, or tell them it exists.
        var transactionId = NewTransactionId();
        await SaveNewAsync(New(transactionId));

        await SaveNewAsync(New(transactionId, customerId: Guid.CreateVersion7()));
    }

    [Fact]
    public async Task A_client_cannot_use_one_submission_key_for_two_disputes()
    {
        // The application looks the key up first, but two simultaneous retries can both miss it. Only one can pass the
        // unique index.
        var key = Guid.NewGuid().ToString();
        await SaveNewAsync(New(submissionKey: new SubmissionKey(key, Fingerprint)));

        var refused = await Should.ThrowAsync<DbUpdateException>(() => SaveNewAsync(New(submissionKey: new SubmissionKey(key, Fingerprint))));

        var postgres = refused.InnerException.ShouldBeOfType<PostgresException>();
        postgres.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
        postgres.ConstraintName.ShouldBe("ux_disputes_idempotency_key");
    }

    [Fact]
    public async Task Submission_keys_belong_to_one_client_so_two_clients_may_choose_the_same_one()
    {
        var key = Guid.NewGuid().ToString();
        await SaveNewAsync(New(submissionKey: new SubmissionKey(key, Fingerprint)));
        await SaveNewAsync(New(customerId: Guid.CreateVersion7(), submissionKey: new SubmissionKey(key, Fingerprint)));

        await using var context = database.CreateContext();
        (await context.Disputes.CountAsync(d => d.IdempotencyKey == key, Token)).ShouldBe(2);
    }

    [Fact]
    public async Task A_withdrawn_dispute_no_longer_blocks_a_new_one()
    {
        var transactionId = NewTransactionId();
        var first = New(transactionId);
        first.Withdraw(first.CreatedAt.AddMinutes(5));
        await SaveNewAsync(first);

        await SaveNewAsync(New(transactionId));
    }

    [Fact]
    public async Task A_declined_dispute_still_blocks_a_new_one_while_it_can_be_appealed()
    {
        var transactionId = NewTransactionId();
        var first = New(transactionId);
        first.Claim(AgentLerato, first.CreatedAt.AddMinutes(5));
        first.Decline(AgentLerato, Explanation, Policy, first.CreatedAt.AddMinutes(10));
        await SaveNewAsync(first);

        var refused = await Should.ThrowAsync<DbUpdateException>(() => SaveNewAsync(New(transactionId)));

        refused.InnerException.ShouldBeOfType<PostgresException>().ConstraintName.ShouldBe("ux_disputes_open_per_client_transaction");
    }

    [Fact]
    public async Task A_stale_update_fails_instead_of_overwriting_someone_else_s_change()
    {
        var dispute = New();
        await SaveNewAsync(dispute);
        await using var agentContext = database.CreateContext();
        await using var clientContext = database.CreateContext();
        var asSeenByAgent = await agentContext.Disputes.SingleAsync(d => d.Id == dispute.Id, Token);
        var asSeenByClient = await clientContext.Disputes.SingleAsync(d => d.Id == dispute.Id, Token);

        asSeenByAgent.Claim(AgentLerato, Now);
        await agentContext.SaveChangesAsync(Token);
        asSeenByClient.Withdraw(Now);

        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => clientContext.SaveChangesAsync(Token));

        await using var check = database.CreateContext();
        (await check.Disputes.SingleAsync(d => d.Id == dispute.Id, Token)).Status.ShouldBe(DisputeStatus.InReview);
    }

    [Fact]
    public async Task Timeline_events_are_stored_in_their_month_s_partition()
    {
        var dispute = New();
        await SaveNewAsync(dispute);

        var partition = await PartitionOfFirstEventAsync(dispute.Id);

        partition.ShouldBe($"disputes.dispute_events_{dispute.Events[0].OccurredAt.UtcDateTime:yyyy_MM}");
    }

    [Fact]
    public async Task Events_outside_the_prepared_months_go_to_the_default_partition()
    {
        var dispute = New(at: new DateTimeOffset(2020, 5, 4, 9, 0, 0, SouthAfricanCalendar.Offset));
        await SaveNewAsync(dispute);

        (await PartitionOfFirstEventAsync(dispute.Id)).ShouldBe("disputes.dispute_events_default");
    }

    private async Task SaveNewAsync(Dispute dispute)
    {
        await using var context = database.CreateContext();
        context.Disputes.Add(dispute);
        await context.SaveChangesAsync(Token);
    }

    private Task<string> PartitionOfFirstEventAsync(Guid disputeId) =>
        database.ScalarAsync<string>(
            "SELECT tableoid::regclass::text FROM disputes.dispute_events WHERE dispute_id = @id LIMIT 1",
            parameters: [Id(disputeId)]);

    private const string Fingerprint = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";
}
