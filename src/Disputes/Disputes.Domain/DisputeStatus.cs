namespace DisputePortal.Disputes.Domain;

/// <summary>Where a dispute is in its life. Changes only through <see cref="Dispute"/> methods.</summary>
public enum DisputeStatus
{
    Submitted,
    InReview,
    AwaitingClientInfo,

    /// <summary>An agent upheld the dispute, but the credit is above the threshold and needs a supervisor's approval.</summary>
    PendingApproval,

    /// <summary>The dispute was decided in the client's favour; money is being returned.</summary>
    Upheld,

    Declined,
    Appealed,
    Withdrawn,
    Closed,
}

/// <summary>
/// Where a dispute sits in the agent queue. Higher priority is worked first, then the earliest resolution date. The
/// numbers are stored and sorted on, so they must not change.
/// </summary>
public enum DisputePriority
{
    Standard = 0,

    /// <summary>The client has told us they can't cover essentials without this money.</summary>
    High = 1,
}

/// <summary>The final result recorded when a dispute ends.</summary>
public enum DisputeOutcome
{
    Refunded,
    Reversed,
    Declined,
    Withdrawn,
}

/// <summary>
/// The dispute state machine: which status may follow which. Every status change in the system goes through this
/// table, so an impossible change (for example withdrawing a closed dispute) cannot happen anywhere.
/// </summary>
public static class DisputeTransitions
{
    private static readonly Dictionary<DisputeStatus, DisputeStatus[]> Allowed = new()
    {
        [DisputeStatus.Submitted] = [DisputeStatus.InReview, DisputeStatus.Withdrawn],
        [DisputeStatus.InReview] =
        [
            DisputeStatus.AwaitingClientInfo, DisputeStatus.PendingApproval, DisputeStatus.Upheld, DisputeStatus.Declined,
        ],
        [DisputeStatus.AwaitingClientInfo] = [DisputeStatus.InReview, DisputeStatus.Withdrawn, DisputeStatus.Declined],
        [DisputeStatus.PendingApproval] = [DisputeStatus.Upheld, DisputeStatus.Declined],
        [DisputeStatus.Upheld] = [DisputeStatus.Closed],
        [DisputeStatus.Declined] = [DisputeStatus.Appealed, DisputeStatus.Closed],
        [DisputeStatus.Appealed] = [DisputeStatus.InReview],
        [DisputeStatus.Withdrawn] = [],
        [DisputeStatus.Closed] = [],
    };

    /// <summary>
    /// Statuses that do not block a new dispute on the same transaction and appear under the client's History tab.
    /// The database enforces "one open dispute per transaction" with a partial unique index over the other statuses.
    /// A declined dispute stays active until it closes, because the client can still appeal it: a second dispute on
    /// the same transaction would otherwise stop that appeal.
    /// </summary>
    public static IReadOnlyList<DisputeStatus> InactiveStatuses { get; } = [DisputeStatus.Withdrawn, DisputeStatus.Closed];

    public static bool IsAllowed(DisputeStatus from, DisputeStatus to) => Allowed[from].Contains(to);

    /// <summary>True while the dispute is being worked on; shown under the client's Active tab.</summary>
    public static bool IsActive(DisputeStatus status) => !InactiveStatuses.Contains(status);
}
