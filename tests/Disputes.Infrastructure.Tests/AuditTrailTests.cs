using System.Diagnostics;
using DisputePortal.BuildingBlocks.Auditing;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static DisputePortal.Disputes.Infrastructure.Tests.TestDisputes;

namespace DisputePortal.Disputes.Infrastructure.Tests;

/// <summary>The audit trail is written on every save, chains correctly, survives storage and shows tampering.</summary>
public sealed class AuditTrailTests(PostgresDatabase database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_timeline_event_gets_one_audit_record_and_the_chain_checks_out_after_storage()
    {
        var dispute = await LodgeAsync();
        await ChangeAsync(dispute.Id, d => d.Claim(AgentLerato, Now));
        await ChangeAsync(dispute.Id, d => d.RequestInformation(AgentLerato, "Do you have the till slip?", Policy, Now));
        await ChangeAsync(dispute.Id, d => d.ProvideInformation("Yes, it shows one coffee.", Now));

        await using var context = database.CreateContext();
        var events = (await context.Disputes.Include(d => d.Events).SingleAsync(d => d.Id == dispute.Id, Token)).Events;
        var chain = await ChainAsync(context, dispute.Id);

        chain.Count.ShouldBe(events.Count);
        chain.Select(r => r.Position).ShouldBe([1, 2, 3, 4]);
        chain.Select(r => r.Action).ShouldBe(events.OrderBy(e => e.OccurredAt).Select(e => e.Type));
        chain.Select(r => r.Data["eventId"]).ShouldBe(events.OrderBy(e => e.OccurredAt).Select(e => e.Id.ToString()));
        chain.Select(r => r.Data["channel"]).ShouldBe(events.OrderBy(e => e.OccurredAt).Select(e => e.Channel.ToString()));
        AuditHash.Verify(chain).ShouldBe(AuditVerification.Intact);
    }

    [Fact]
    public async Task Free_text_stays_in_the_timeline_and_only_its_fingerprint_goes_into_the_audit_trail()
    {
        const string Question = "Please send the till slip for the second charge.";
        var dispute = await LodgeAsync();
        await ChangeAsync(dispute.Id, d => d.Claim(AgentLerato, Now));
        await ChangeAsync(dispute.Id, d => d.RequestInformation(AgentLerato, Question, Policy, Now));

        await using var context = database.CreateContext();
        var questionEvent = (await context.Disputes.Include(d => d.Events).SingleAsync(d => d.Id == dispute.Id, Token))
            .Events.Single(e => e.Type == DisputeEventTypes.InformationRequested);
        var audited = (await ChainAsync(context, dispute.Id)).Single(r => r.Action == DisputeEventTypes.InformationRequested);

        questionEvent.Data["question"].ShouldBe(Question);
        audited.Data["question"].ShouldBe(PostgresDatabase.Fingerprint.Of(questionEvent.Id, Question));
        audited.Data["question"].ShouldStartWith("hmac-sha256:");
    }

    [Fact]
    public async Task Every_kind_of_free_text_is_fingerprinted_in_the_audit_trail()
    {
        // What the automatic checks found, a question, an answer, the reason a date moved, a decline explanation and
        // what was considered, and appeal grounds: every key the domain marks as free text.
        var dispute = await LodgeAsync();
        await ChangeAsync(dispute.Id, d => d.RecordAutomaticChecks("We found another payment to Ubuntu Coffee Co.", Now));
        await ChangeAsync(dispute.Id, d => d.Claim(AgentLerato, Now));
        await ChangeAsync(dispute.Id, d => d.RequestInformation(AgentLerato, "Do you have the till slip?", Policy, Now));
        await ChangeAsync(dispute.Id, d => d.ProvideInformation("Yes, attached.", Now));
        await ChangeAsync(dispute.Id, d => d.AddEvidence(
            new EvidenceUpload("till slip.pdf", EvidenceRules.Pdf, 1_000, new string('a', 64), MalwareScan.Clean), Now));
        await ChangeAsync(dispute.Id, d => d.ChangeResolutionDate(AgentLerato, Now.AddDays(40), "Waiting for the merchant.", Policy, Now));
        await ChangeAsync(dispute.Id, d => d.Decline(AgentLerato, Explanation, Policy, Now));
        await ChangeAsync(dispute.Id, d => d.Appeal("The merchant confirmed it was one order.", Policy, Now));

        await using var context = database.CreateContext();
        var events = (await context.Disputes.Include(d => d.Events).SingleAsync(d => d.Id == dispute.Id, Token)).Events;
        var chain = await ChainAsync(context, dispute.Id);

        var covered = new HashSet<string>(StringComparer.Ordinal);
        foreach (var disputeEvent in events)
        {
            var record = chain.Single(r => r.Data["eventId"] == disputeEvent.Id.ToString());
            foreach (var key in disputeEvent.Data.Keys.Where(DisputeEvent.FreeTextKeys.Contains))
            {
                record.Data[key].ShouldBe(PostgresDatabase.Fingerprint.Of(disputeEvent.Id, disputeEvent.Data[key]));
                covered.Add(key);
            }
        }

        covered.ShouldBe(DisputeEvent.FreeTextKeys, ignoreOrder: true);
    }

    [Fact]
    public async Task Audit_records_carry_the_trace_id_of_the_request_that_made_the_change()
    {
        using var request = new Activity("submit-dispute").Start();

        var dispute = await LodgeAsync();

        await using var context = database.CreateContext();
        (await ChainAsync(context, dispute.Id)).Single().TraceId.ShouldBe(request.TraceId.ToHexString());
    }

    [Fact]
    public async Task A_save_that_fails_leaves_no_audit_record_behind_so_a_retry_audits_each_event_once()
    {
        var dispute = await LodgeAsync();
        await using var staleContext = database.CreateContext();
        var stale = await staleContext.Disputes.SingleAsync(d => d.Id == dispute.Id, Token);
        await ChangeAsync(dispute.Id, d => d.Claim(AgentLerato, Now));

        stale.Withdraw(Now);
        await Should.ThrowAsync<DbUpdateConcurrencyException>(() => staleContext.SaveChangesAsync(Token));

        staleContext.ChangeTracker.Entries<AuditRecord>().ShouldBeEmpty();

        // The caller reloads and tries again with what the database actually holds.
        await ChangeAsync(dispute.Id, d => d.RequestInformation(AgentLerato, "Do you have the till slip?", Policy, Now));
        await using var context = database.CreateContext();
        var chain = await ChainAsync(context, dispute.Id);
        chain.Select(r => r.Action).ShouldBe(
            [DisputeEventTypes.Submitted, DisputeEventTypes.CaseClaimed, DisputeEventTypes.InformationRequested]);
        AuditHash.Verify(chain).IsIntact.ShouldBeTrue();
    }

    [Fact]
    public async Task Two_records_can_never_take_the_same_place_in_a_chain()
    {
        var dispute = await LodgeAsync();

        var refused = await Should.ThrowAsync<PostgresException>(() => database.ExecuteAsync(
            """
            INSERT INTO disputes.audit_records
                (position, occurred_at, actor_type, actor_id, action, entity_type, entity_id, data, trace_id, hash)
            VALUES (1, now(), 'System', 'test', 'Forged', 'Dispute', @id, '{}', '', '\x00')
            """,
            parameters: [Id(dispute.Id)]));

        refused.SqlState.ShouldBe(PostgresErrorCodes.UniqueViolation);
        refused.ConstraintName.ShouldBe("ux_audit_records_chain_position");
    }

    [Fact]
    public async Task A_record_changed_behind_the_database_s_back_is_detected_and_pinpointed()
    {
        // Only an owner can switch the trigger off, and the chain still shows exactly which record was changed.
        var dispute = await LodgeAsync();
        await ChangeAsync(dispute.Id, d => d.Claim(AgentLerato, Now));
        await database.ExecuteAsync(
            """
            ALTER TABLE disputes.audit_records DISABLE TRIGGER audit_records_append_only;
            UPDATE disputes.audit_records SET actor_id = 'someone-else' WHERE entity_id = @id AND position = 2;
            ALTER TABLE disputes.audit_records ENABLE TRIGGER audit_records_append_only;
            """,
            asOwner: true,
            Id(dispute.Id));

        await using var context = database.CreateContext();
        var chain = await ChainAsync(context, dispute.Id);
        var result = AuditHash.Verify(chain);

        result.IsIntact.ShouldBeFalse();
        result.FirstBrokenSeq.ShouldBe(chain[1].Seq);
        result.Problem.ShouldBe("The record's content does not match its hash.");
    }

    private async Task<Dispute> LodgeAsync()
    {
        var dispute = New();
        await using var context = database.CreateContext();
        context.Disputes.Add(dispute);
        await context.SaveChangesAsync(Token);
        return dispute;
    }

    private async Task ChangeAsync(Guid disputeId, Action<Dispute> change)
    {
        await using var context = database.CreateContext();
        var dispute = await context.Disputes.SingleAsync(d => d.Id == disputeId, Token);
        change(dispute);
        await context.SaveChangesAsync(Token);
    }

    private static Task<List<AuditRecord>> ChainAsync(DisputesDbContext context, Guid disputeId) =>
        context.AuditRecords.Where(r => r.EntityId == disputeId).OrderBy(r => r.Position).ToListAsync(Token);
}
