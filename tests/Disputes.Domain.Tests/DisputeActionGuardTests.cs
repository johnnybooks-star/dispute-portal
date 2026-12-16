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

    private static readonly DisputeStatus[] OpenStatuses = [.. Enum.GetValues<DisputeStatus>().Except(DisputeTransitions.InactiveStatuses)];

    // Steps an action needs first in a status where it is allowed, for example a flag to remove.
    private static readonly Dictionary<string, Action<Dispute>> Preparation = new()
    {
        ["RemoveHardship"] = d => d.DeclareHardship(Soon),
    };

    private static readonly Dictionary<string, (Action<Dispute> Act, DisputeStatus[] AllowedFrom)> Actions = new()
    {
        ["Claim"] = (d => d.Claim(AgentSipho, Soon), [DisputeStatus.Submitted, DisputeStatus.Appealed]),
        ["RequestInformation"] =
            (d => d.RequestInformation(AgentLerato, "Do you have the till slip?", Policy, Soon), [DisputeStatus.InReview]),
        ["ProvideInformation"] =
            (d => d.ProvideInformation("Till slip attached.", Soon), [DisputeStatus.AwaitingClientInfo]),
        ["ExpireInformationRequest"] =
            (d => d.ExpireInformationRequest(Policy, Now.AddDays(30)), [DisputeStatus.AwaitingClientInfo]),
        ["Withdraw"] = (d => d.Withdraw(Soon), [DisputeStatus.Submitted, DisputeStatus.AwaitingClientInfo]),
        ["Uphold"] = (d => d.Uphold(AgentLerato, Policy, Soon), [DisputeStatus.InReview]),
        ["ApproveCredit"] = (d => d.ApproveCredit(SupervisorJohan, Soon), [DisputeStatus.PendingApproval]),
        ["RejectCredit"] =
            (d => d.RejectCredit(SupervisorJohan, Explanation, Policy, Soon), [DisputeStatus.PendingApproval]),
        ["Decline"] =
            (d => d.Decline(AgentLerato, Explanation, Policy, Soon), [DisputeStatus.InReview]),
        ["Appeal"] =
            (d => d.Appeal("The merchant confirmed it was one order.", Policy, Soon), [DisputeStatus.Declined]),
        ["CompleteResolution"] = (d => d.CompleteResolution(DisputeOutcome.Refunded, Soon), [DisputeStatus.Upheld]),
        ["CloseAfterAppealWindow"] = (d => d.CloseAfterAppealWindow(Policy, Now.AddDays(60)), [DisputeStatus.Declined]),
        ["ChangeResolutionDate"] =
            (d => d.ChangeResolutionDate(AgentLerato, Now.AddDays(40), "Waiting for the merchant's records.", Policy, Soon),
                [DisputeStatus.InReview, DisputeStatus.AwaitingClientInfo]),

        // The system's checks run once, at lodging, before anyone picks the dispute up.
        ["RecordAutomaticChecks"] = (d => d.RecordAutomaticChecks("We found another payment.", Soon), [DisputeStatus.Submitted]),

        // Hardship can be declared at any point while the dispute is still open, including while an appeal is possible.
        ["DeclareHardship"] = (d => d.DeclareHardship(Soon), OpenStatuses),
        ["AddEvidence"] = (d => d.AddEvidence(new EvidenceUpload("receipt.pdf", EvidenceRules.Pdf, 1_000, new string('a', 64), MalwareScan.Clean), Soon), OpenStatuses),
        ["RemoveHardship"] = (d => d.RemoveHardship(Soon.AddMinutes(1)), OpenStatuses),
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
        if (allowedFrom.Contains(status) && Preparation.TryGetValue(action, out var prepare))
        {
            prepare(dispute);
        }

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

    // Public methods that only check whether an action may happen and change nothing. Each must agree with its action.
    private static readonly string[] Checks = ["EnsureCanAddEvidence"];

    [Theory]
    [MemberData(nameof(Every_status))]
    public void The_check_before_adding_a_document_refuses_exactly_when_adding_one_would(DisputeStatus status)
    {
        var dispute = InStatus(status);
        var version = dispute.Version;
        var events = dispute.Events.Count;

        var checkRefused = Record.Exception(dispute.EnsureCanAddEvidence);
        dispute.Version.ShouldBe(version);
        dispute.Events.Count.ShouldBe(events);

        var addRefused = Record.Exception(() => Actions["AddEvidence"].Act(dispute));
        checkRefused?.GetType().ShouldBe(addRefused?.GetType());
        (checkRefused is null).ShouldBe(addRefused is null);
    }

    [Fact]
    public void The_check_before_adding_a_document_refuses_a_sixth()
    {
        var dispute = InStatus(DisputeStatus.InReview);
        for (var i = 0; i < EvidenceRules.MaxFilesPerDispute; i++)
        {
            Actions["AddEvidence"].Act(dispute);
        }

        Should.Throw<DisputeRuleViolationException>(dispute.EnsureCanAddEvidence)
            .Violations.ShouldHaveSingleItem().Code.ShouldBe("TooManyDocuments");
    }

    public static TheoryData<DisputeStatus> Every_status() => [.. Enum.GetValues<DisputeStatus>()];

    [Fact]
    public void The_grid_covers_every_public_action()
    {
        var actions = typeof(Dispute)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => !m.IsSpecialName && !Checks.Contains(m.Name))
            .Select(m => m.Name)
            .Distinct()
            .Order();

        actions.ShouldBe(Actions.Keys.Order());
    }
}
