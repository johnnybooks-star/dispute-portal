using DisputePortal.Disputes.Domain;

namespace DisputePortal.Disputes.Application;

/// <summary>What a member of staff may do. Supervisors can also do everything an agent can.</summary>
public enum StaffRole
{
    Agent,
    Supervisor,
}

/// <summary>A signed-in member of staff, as the gateway identified them.</summary>
/// <param name="Id">Their staff id, recorded on every action they take.</param>
/// <param name="Role">What they may do.</param>
/// <param name="FirstName">How the workbench greets them. Never shown to clients.</param>
public sealed record StaffMember(Guid Id, StaffRole Role, string FirstName);

/// <summary>The work in front of a member of staff.</summary>
/// <param name="Unassigned">Cases nobody has picked up yet, in the order they should be worked.</param>
/// <param name="Mine">Cases this person is working on.</param>
/// <param name="Approvals">Credits waiting for a supervisor that this person may decide; empty for agents.</param>
/// <param name="WaitingOnClients">Cases waiting for a client's answer, for anyone to see.</param>
public sealed record StaffWork(
    IReadOnlyList<Dispute> Unassigned,
    IReadOnlyList<Dispute> Mine,
    IReadOnlyList<Dispute> Approvals,
    IReadOnlyList<Dispute> WaitingOnClients);

/// <summary>What a member of staff can do with one dispute now.</summary>
public sealed record StaffActions(
    bool CanClaim,
    bool CanRequestInformation,
    bool CanDecide,
    bool CanChangeResolutionDate,
    bool CanCompleteResolution,
    bool CanApproveCredit,
    bool NeedsApproval,
    string? WhyNot);

/// <summary>
/// The staff use cases: the queue, claiming work, and every decision on a dispute. The rules (who may act when, four
/// eyes, the appeal going to someone else) live in the domain; this layer loads, checks the version the person was
/// looking at, applies the change and saves it.
/// </summary>
public sealed class StaffDisputes(IDisputeStore store, ICoreBanking coreBanking, DisputePolicy policy, TimeProvider clock)
{
    public async Task<StaffWork> QueueAsync(StaffMember staff, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(staff);
        var open = await store.ListOpenForStaffAsync(cancellationToken);

        return new StaffWork(
            [.. open.Where(d => d.AssignedAgentId is null && d.Status is DisputeStatus.Submitted or DisputeStatus.Appealed)
                .OrderByDescending(d => d.Priority).ThenBy(d => d.SlaDueAt)],
            [.. open.Where(d => d.AssignedAgentId == staff.Id && d.Status == DisputeStatus.InReview).OrderBy(d => d.SlaDueAt)],
            staff.Role == StaffRole.Supervisor
                ? [.. open.Where(d => d.Status == DisputeStatus.PendingApproval && MayApprove(d, staff)).OrderBy(d => d.SlaDueAt)]
                : [],
            [.. open.Where(d => d.Status == DisputeStatus.AwaitingClientInfo).OrderBy(d => d.ClientInfoDueAt)]);
    }

    /// <summary>Gives the agent the next case, or throws when there is none.</summary>
    public async Task<Dispute> ClaimNextAsync(StaffMember staff, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(staff);
        return await store.ClaimNextAsync(staff.Id, clock.GetUtcNow(), cancellationToken)
            ?? throw new NotFoundException("There are no cases waiting. Well done.");
    }

    public async Task<Dispute> GetAsync(Guid disputeId, CancellationToken cancellationToken) =>
        await store.FindForStaffAsync(disputeId, cancellationToken) ?? throw new NotFoundException();

    /// <summary>
    /// The client's other payments to the same merchant, so the consultant can see the pattern without searching. Only
    /// shown to staff, who need it to decide.
    /// </summary>
    public async Task<IReadOnlyList<TransactionSnapshot>> SameMerchantAsync(Dispute dispute, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dispute);
        var all = await coreBanking.ListTransactionsAsync(dispute.CustomerId, cancellationToken);
        return [.. all.Where(t => t.TransactionId != dispute.TransactionId
            && string.Equals(t.MerchantName, dispute.Transaction.MerchantName, StringComparison.OrdinalIgnoreCase))];
    }

    public StaffActions ActionsFor(Dispute dispute, StaffMember staff)
    {
        ArgumentNullException.ThrowIfNull(dispute);
        ArgumentNullException.ThrowIfNull(staff);
        var mine = dispute.AssignedAgentId == staff.Id;
        var inReview = dispute.Status == DisputeStatus.InReview;
        var canClaim = dispute.AssignedAgentId is null && dispute.Status is DisputeStatus.Submitted or DisputeStatus.Appealed
            && !(dispute.Status == DisputeStatus.Appealed && (dispute.DeclinedByAgentId == staff.Id || dispute.ApprovalDecidedBy == staff.Id));

        string? whyNot = null;
        if (dispute.Status == DisputeStatus.PendingApproval && !MayApprove(dispute, staff))
        {
            whyNot = staff.Role != StaffRole.Supervisor
                ? "Waiting for a supervisor to approve the credit."
                : "You asked for or worked on this credit, so another supervisor must approve it (four eyes).";
        }
        else if (dispute.Status == DisputeStatus.Appealed && !canClaim && dispute.AssignedAgentId is null)
        {
            whyNot = "You decided this dispute before, so someone else must review the appeal.";
        }
        else if (!mine && dispute.AssignedAgentId is not null && inReview)
        {
            whyNot = "Another consultant is working on this case.";
        }

        return new StaffActions(
            CanClaim: canClaim,
            CanRequestInformation: mine && inReview,
            CanDecide: mine && inReview,
            CanChangeResolutionDate: mine && dispute.Status is DisputeStatus.InReview or DisputeStatus.AwaitingClientInfo,
            CanCompleteResolution: dispute.Status == DisputeStatus.Upheld,
            CanApproveCredit: dispute.Status == DisputeStatus.PendingApproval && MayApprove(dispute, staff),
            NeedsApproval: dispute.DisputedAmount > policy.ApprovalThreshold,
            WhyNot: whyNot);
    }

    public Task<Dispute> ClaimAsync(StaffMember staff, Guid disputeId, int version, CancellationToken cancellationToken) =>
        ChangeAsync(disputeId, version, (d, now) => d.Claim(staff.Id, now), cancellationToken);

    public Task<Dispute> RequestInformationAsync(StaffMember staff, Guid disputeId, int version, string question, CancellationToken cancellationToken) =>
        ChangeAsync(disputeId, version, (d, now) => d.RequestInformation(staff.Id, question, policy, now), cancellationToken);

    public Task<Dispute> UpholdAsync(StaffMember staff, Guid disputeId, int version, CancellationToken cancellationToken) =>
        ChangeAsync(disputeId, version, (d, now) => d.Uphold(staff.Id, policy, now), cancellationToken);

    public Task<Dispute> DeclineAsync(StaffMember staff, Guid disputeId, int version, DeclineExplanation explanation, CancellationToken cancellationToken) =>
        ChangeAsync(disputeId, version, (d, now) => d.Decline(staff.Id, explanation, policy, now), cancellationToken);

    /// <summary>Moves the resolution date to the end of the chosen South African day, with a reason the client sees.</summary>
    public Task<Dispute> ChangeResolutionDateAsync(
        StaffMember staff, Guid disputeId, int version, DateOnly newDate, string reason, CancellationToken cancellationToken) =>
        ChangeAsync(disputeId, version, (d, now) => d.ChangeResolutionDate(
            staff.Id, new DateTimeOffset(newDate.ToDateTime(new TimeOnly(17, 0)), SouthAfricanCalendar.Offset), reason, policy, now),
            cancellationToken);

    /// <summary>Records that the money went back to the client, which closes the dispute.</summary>
    public Task<Dispute> CompleteResolutionAsync(
        StaffMember staff, Guid disputeId, int version, DisputeOutcome outcome, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(staff);
        if (outcome is not (DisputeOutcome.Refunded or DisputeOutcome.Reversed))
        {
            throw new DisputeRuleViolationException(new RuleViolation(
                "OutcomeNotARefund", "Choose how the money went back: refunded or reversed."));
        }

        return ChangeAsync(disputeId, version, (d, now) => d.CompleteResolution(outcome, now), cancellationToken);
    }

    public Task<Dispute> ApproveCreditAsync(StaffMember staff, Guid disputeId, int version, CancellationToken cancellationToken)
    {
        RequireSupervisor(staff);
        return ChangeAsync(disputeId, version, (d, now) => d.ApproveCredit(staff.Id, now), cancellationToken);
    }

    public Task<Dispute> RejectCreditAsync(
        StaffMember staff, Guid disputeId, int version, DeclineExplanation explanation, CancellationToken cancellationToken)
    {
        RequireSupervisor(staff);
        return ChangeAsync(disputeId, version, (d, now) => d.RejectCredit(staff.Id, explanation, policy, now), cancellationToken);
    }

    private static bool MayApprove(Dispute dispute, StaffMember staff) =>
        staff.Role == StaffRole.Supervisor && dispute.ApprovalRequestedBy != staff.Id && dispute.AssignedAgentId != staff.Id;

    private static void RequireSupervisor(StaffMember staff)
    {
        ArgumentNullException.ThrowIfNull(staff);
        if (staff.Role != StaffRole.Supervisor)
        {
            throw new StaffNotAllowedException("Only a supervisor can approve or reject a credit.");
        }
    }

    private async Task<Dispute> ChangeAsync(
        Guid disputeId, int expectedVersion, Action<Dispute, DateTimeOffset> change, CancellationToken cancellationToken)
    {
        var dispute = await GetAsync(disputeId, cancellationToken);
        if (dispute.Version != expectedVersion)
        {
            throw new DisputeChangedException();
        }

        change(dispute, clock.GetUtcNow());
        await store.SaveAsync(cancellationToken);
        return dispute;
    }
}
