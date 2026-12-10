namespace DisputePortal.Disputes.Domain.Tests;

/// <summary>
/// Pins the state machine. Every pair of statuses is checked, so adding or removing a transition is a deliberate,
/// visible change to this list.
/// </summary>
public sealed class DisputeTransitionsTests
{
    private static readonly HashSet<(DisputeStatus From, DisputeStatus To)> Expected =
    [
        (DisputeStatus.Submitted, DisputeStatus.InReview),
        (DisputeStatus.Submitted, DisputeStatus.Withdrawn),
        (DisputeStatus.InReview, DisputeStatus.AwaitingClientInfo),
        (DisputeStatus.InReview, DisputeStatus.PendingApproval),
        (DisputeStatus.InReview, DisputeStatus.Upheld),
        (DisputeStatus.InReview, DisputeStatus.Declined),
        (DisputeStatus.AwaitingClientInfo, DisputeStatus.InReview),
        (DisputeStatus.AwaitingClientInfo, DisputeStatus.Withdrawn),
        (DisputeStatus.AwaitingClientInfo, DisputeStatus.Declined),
        (DisputeStatus.PendingApproval, DisputeStatus.Upheld),
        (DisputeStatus.PendingApproval, DisputeStatus.Declined),
        (DisputeStatus.Upheld, DisputeStatus.Closed),
        (DisputeStatus.Declined, DisputeStatus.Appealed),
        (DisputeStatus.Declined, DisputeStatus.Closed),
        (DisputeStatus.Appealed, DisputeStatus.InReview),
    ];

    public static TheoryData<DisputeStatus, DisputeStatus> AllPairs()
    {
        var data = new TheoryData<DisputeStatus, DisputeStatus>();
        foreach (var from in Enum.GetValues<DisputeStatus>())
        {
            foreach (var to in Enum.GetValues<DisputeStatus>())
            {
                data.Add(from, to);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void Only_the_agreed_transitions_are_allowed(DisputeStatus from, DisputeStatus to) =>
        DisputeTransitions.IsAllowed(from, to).ShouldBe(Expected.Contains((from, to)), $"{from} -> {to}");

    [Theory]
    [InlineData(DisputeStatus.Withdrawn)]
    [InlineData(DisputeStatus.Closed)]
    public void Ended_disputes_cannot_change(DisputeStatus terminal) =>
        Enum.GetValues<DisputeStatus>().ShouldAllBe(to => !DisputeTransitions.IsAllowed(terminal, to));

    [Theory]
    [InlineData(DisputeStatus.Submitted, true)]
    [InlineData(DisputeStatus.InReview, true)]
    [InlineData(DisputeStatus.AwaitingClientInfo, true)]
    [InlineData(DisputeStatus.PendingApproval, true)]
    [InlineData(DisputeStatus.Upheld, true)]
    [InlineData(DisputeStatus.Appealed, true)]
    [InlineData(DisputeStatus.Declined, false)]
    [InlineData(DisputeStatus.Withdrawn, false)]
    [InlineData(DisputeStatus.Closed, false)]
    public void Active_tab_shows_disputes_still_being_worked_on(DisputeStatus status, bool active) =>
        DisputeTransitions.IsActive(status).ShouldBe(active);
}
