using DisputePortal.Disputes.Application;
using DisputePortal.Disputes.Domain;
using DisputePortal.Disputes.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using static DisputePortal.Disputes.Infrastructure.Tests.TestDisputes;

namespace DisputePortal.Disputes.Infrastructure.Tests;

/// <summary>
/// The staff queue and the SLA sweep against a real PostgreSQL, as the API's least-privilege login. The cases here are
/// lodged years in the past so they sort ahead of, and are swept apart from, what other tests create.
/// </summary>
public sealed class StaffWorkTests(PostgresDatabase database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Agents_claiming_at_the_same_moment_each_get_a_different_case()
    {
        // Hardship cases from long ago come first in the queue, so these six are what six agents get.
        var lodged = Now.AddYears(-1);
        for (var i = 0; i < 6; i++)
        {
            var dispute = New(at: lodged.AddMinutes(i));
            dispute.DeclareHardship(lodged.AddMinutes(i));
            await SaveNewAsync(dispute);
        }

        var agents = Enumerable.Range(0, 6).Select(_ => Guid.CreateVersion7()).ToList();
        var claims = await Task.WhenAll(agents.Select(async agent =>
        {
            await using var context = database.CreateContext();
            var claimed = await new DisputeStore(context).ClaimNextAsync(agent, Now, Token);
            return (Agent: agent, Dispute: claimed.ShouldNotBeNull());
        }));

        claims.Select(c => c.Dispute.Id).Distinct().Count().ShouldBe(6);
        await using var check = database.CreateContext();
        foreach (var (agent, dispute) in claims)
        {
            var stored = await check.Disputes.SingleAsync(d => d.Id == dispute.Id, Token);
            stored.AssignedAgentId.ShouldBe(agent);
            stored.Status.ShouldBe(DisputeStatus.InReview);
        }
    }

    [Fact]
    public async Task An_appeal_never_goes_back_to_the_agent_who_declined_it()
    {
        // The appeal is first in the queue; a decoy is second. The agent who declined gets the decoy, anyone else the
        // appeal.
        var lodged = Now.AddYears(-2);
        var appeal = New(at: lodged);
        appeal.DeclareHardship(lodged);
        appeal.Claim(AgentLerato, lodged.AddHours(1));
        appeal.Decline(AgentLerato, Explanation, Policy, lodged.AddHours(2));
        appeal.Appeal("The merchant confirmed it was one order.", Policy, lodged.AddDays(1));
        var decoy = New(at: lodged.AddMinutes(1));
        decoy.DeclareHardship(lodged.AddMinutes(1));
        await SaveNewAsync(appeal);
        await SaveNewAsync(decoy);

        await using (var context = database.CreateContext())
        {
            (await new DisputeStore(context).ClaimNextAsync(AgentLerato, Now, Token)).ShouldNotBeNull().Id.ShouldBe(decoy.Id);
        }

        await using (var context = database.CreateContext())
        {
            (await new DisputeStore(context).ClaimNextAsync(AgentSipho, Now, Token)).ShouldNotBeNull().Id.ShouldBe(appeal.Id);
        }
    }

    [Fact]
    public async Task The_sweep_declines_an_unanswered_question_and_closes_a_decline_only_once_its_appeal_window_has_passed()
    {
        // A fixed Monday with no public holiday in the weeks after it. The question has five business days to be
        // answered, and business days skip weekends and public holidays, so a start taken from the real clock can push
        // that deadline past the ten days this test allows (it did in the week of Christmas) and fail on a few days a
        // year for no reason in the code.
        var start = new DateTimeOffset(2023, 5, 8, 8, 0, 0, TimeSpan.FromHours(2));
        var question = New(at: start);
        question.Claim(AgentLerato, start.AddHours(1));
        question.RequestInformation(AgentLerato, "Do you have the till slip?", Policy, start.AddHours(2));
        var declined = New(at: start);
        declined.Claim(AgentSipho, start.AddHours(1));
        declined.Decline(AgentSipho, Explanation, Policy, start.AddHours(2));
        await SaveNewAsync(question);
        await SaveNewAsync(declined);

        // Ten days on: the question is overdue, the decline can still be appealed.
        var first = await SweepAtAsync(start.AddDays(10));
        first.QuestionsExpired.ShouldBeGreaterThanOrEqualTo(1);
        (await StatusAsync(question.Id)).ShouldBe(DisputeStatus.Declined);
        (await StatusAsync(declined.Id)).ShouldBe(DisputeStatus.Declined);

        // Forty days on: the first decline's window has passed, so it closes; the expired question's decline, ten days
        // younger, can still be appealed.
        await SweepAtAsync(start.AddDays(40));
        (await StatusAsync(declined.Id)).ShouldBe(DisputeStatus.Closed);
        (await StatusAsync(question.Id)).ShouldBe(DisputeStatus.Declined);
    }

    [Fact]
    public async Task Each_list_holds_the_most_urgent_cases_up_to_its_limit_and_approvals_go_to_supervisors_only()
    {
        // Older than anything else the tests lodge, so these three are the top of the queue.
        var lodged = Now.AddYears(-5);
        var oldest = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var dispute = New(at: lodged.AddMinutes(i));
            dispute.DeclareHardship(lodged.AddMinutes(i));
            await SaveNewAsync(dispute);
            oldest.Add(dispute.Id);
        }

        var credit = New(at: lodged, cents: 650_000);
        credit.Claim(AgentLerato, lodged.AddHours(1));
        credit.Uphold(AgentLerato, Policy, lodged.AddHours(2));
        await SaveNewAsync(credit);

        await using var context = database.CreateContext();
        var store = new DisputeStore(context);
        var agent = await store.ListWorkAsync(new StaffMember(AgentSipho, StaffRole.Agent, "Sipho"), 2, Token);
        var supervisor = await store.ListWorkAsync(new StaffMember(SupervisorJohan, StaffRole.Supervisor, "Johan"), 50, Token);

        agent.Unassigned.Select(d => d.Id).ShouldBe(oldest.Take(2));
        agent.Approvals.ShouldBeEmpty();
        supervisor.Approvals.ShouldContain(d => d.Id == credit.Id);
    }

    private async Task<SweepResult> SweepAtAsync(DateTimeOffset now)
    {
        await using var context = database.CreateContext();
        return await new SlaSweep(new DisputeStore(context), Policy, new FixedClock(now)).RunAsync(Token);
    }

    private async Task<DisputeStatus> StatusAsync(Guid id)
    {
        await using var context = database.CreateContext();
        return (await context.Disputes.SingleAsync(d => d.Id == id, Token)).Status;
    }

    private async Task SaveNewAsync(Dispute dispute)
    {
        await using var context = database.CreateContext();
        context.Disputes.Add(dispute);
        await context.SaveChangesAsync(Token);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
