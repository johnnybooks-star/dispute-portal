using System.Reflection;
using static DisputePortal.Disputes.Domain.Tests.TestData;

namespace DisputePortal.Disputes.Domain.Tests;

/// <summary>
/// Every action, tried from every status. The transition table says which status may follow which; this grid proves
/// each action is also only possible from the statuses where it makes sense. For example, a supervisor cannot approve
/// a credit that no agent asked for, even though "upheld" may follow "in review".
/// </summary>
public sealed class DisputeActionGuardTests
{
    // Two days after the dispute was lodged: inside every window, after every setup step.
    private static readonly DateTimeOffset Soon = Now.AddDays(2);

    private static readonly Dictionary<string, (Action<Dispute> Act, DisputeStatus[] AllowedFrom)> Actions = new()
    {
        ["Claim"] = (d => d.Claim(AgentSipho, Soon), [DisputeStatus.Submitted, DisputeStatus.Appealed]),
        ["RequestInformation"] =
            (d => d.RequestInformation(AgentLerato, "Do you have the till slip?", Policy, Soon), [DisputeStatus.InReview]),
        ["ProvideInformation"] =
            (d => d.ProvideInformation("Till slip attached.", Soon), [DisputeStatus.AwaitingClientInfo]),
        ["ExpireInformationRequest"] =
            (d => d.ExpireInformationRequest(Now.AddDays(30)), [DisputeStatus.AwaitingClientInfo]),
        ["Withdraw"] = (d => d.Withdraw(Soon), [DisputeStatus.Submitted, DisputeStatus.AwaitingClientInfo]),
        ["Uphold"] = (d => d.Uphold(AgentLerato, Policy, Soon), [DisputeStatus.InReview]),
        ["ApproveCredit"] = (d => d.ApproveCredit(SupervisorJohan, Soon), [DisputeStatus.PendingApproval]),
        ["RejectCredit"] =
            (d => d.RejectCredit(SupervisorJohan, "The evidence does not support a credit.", Soon), [DisputeStatus.PendingApproval]),
        ["Decline"] =
            (d => d.Decline(AgentLerato, "The merchant shows two separate orders.", Soon), [DisputeStatus.InReview]),
        ["Appeal"] =
            (d => d.Appeal("The merchant confirmed it was one order.", Policy, Soon), [DisputeStatus.Declined]),
        ["CompleteResolution"] = (d => d.CompleteResolution(DisputeOutcome.Refunded, Soon), [DisputeStatus.Upheld]),
        ["CloseAfterAppealWindow"] = (d => d.CloseAfterAppealWindow(Policy, Now.AddDays(60)), [DisputeStatus.Declined]),
    };

    public static TheoryData<string, DisputeStatus> Every_action_from_every_status()
    {
        var data = new TheoryData<string, DisputeStatus>();
        foreach (var action in Actions.Keys)
        {
            foreach (var status in Enum.GetValues<DisputeStatus>())
            {
                data.Add(action, status);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Every_action_from_every_status))]
    public void Each_action_is_only_possible_from_the_statuses_where_it_makes_sense(string action, DisputeStatus status)
    {
        var (act, allowedFrom) = Actions[action];
        var dispute = InStatus(status);
        var version = dispute.Version;
        var events = dispute.Events.Count;

        if (allowedFrom.Contains(status))
        {
            act(dispute);
            dispute.Version.ShouldBe(version + 1);
            return;
        }

        // A wrong status is reported as such, before any other rule, and nothing changes.
        Should.Throw<InvalidDisputeTransitionException>(() => act(dispute));
        dispute.Status.ShouldBe(status);
        dispute.Version.ShouldBe(version);
        dispute.Events.Count.ShouldBe(events);
    }

    [Fact]
    public void The_grid_covers_every_public_action()
    {
        var actions = typeof(Dispute)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName)
            .Select(m => m.Name)
            .Distinct()
            .Order();

        actions.ShouldBe(Actions.Keys.Order());
    }
}
