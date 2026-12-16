namespace DisputePortal.Disputes.Domain;

/// <summary>
/// An immutable fact in a dispute's life, such as "submitted" or "information requested". The list of events is the
/// dispute's timeline, shown to the client and used to write the audit trail. Events are never changed or deleted.
/// </summary>
public sealed class DisputeEvent
{
    // Used by the persistence layer when loading events.
    private DisputeEvent()
    {
    }

    internal DisputeEvent(
        Guid disputeId,
        int sequence,
        string type,
        Actor actor,
        ContactChannel channel,
        DateTimeOffset occurredAt,
        IReadOnlyDictionary<string, string> data)
    {
        Id = Guid.CreateVersion7(occurredAt);
        DisputeId = disputeId;
        Type = type;
        ActorType = actor.Type;
        ActorId = actor.Id;
        Sequence = sequence;
        Channel = channel;
        OccurredAt = occurredAt;
        Data = data;
    }

    public Guid Id { get; private set; }

    public Guid DisputeId { get; private set; }

    /// <summary>One of the <see cref="DisputeEventTypes"/> constants.</summary>
    public string Type { get; private set; } = string.Empty;

    public ActorType ActorType { get; private set; }

    public string ActorId { get; private set; } = string.Empty;

    /// <summary>
    /// The event's place in the dispute's timeline, from 1. Events can share a moment (lodging with the urgent flag
    /// ticked records two at once), so the timeline is ordered by this number, not by time.
    /// </summary>
    public int Sequence { get; private set; }

    /// <summary>How this step reached the bank: online, chat, the call centre, a branch, the workbench or a process.</summary>
    public ContactChannel Channel { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>Event details as text values, for example the explanation given when a dispute was declined.</summary>
    public IReadOnlyDictionary<string, string> Data { get; private set; } = new Dictionary<string, string>();

    /// <summary>
    /// Keys in <see cref="Data"/> that hold text a person wrote: a question, an answer, an explanation, what was
    /// considered, the grounds for an appeal or the reason a date moved. It can contain personal information, so the permanent audit trail keeps a fingerprint of it, not
    /// the text itself; the text stays in the timeline, which can be archived and deleted when retention ends.
    /// </summary>
    public static IReadOnlySet<string> FreeTextKeys { get; } =
        new HashSet<string>(StringComparer.Ordinal) {
            "question", "answer", "explanation", "considered", "grounds", "changeReason", "checks", "fileName",
        };

    /// <summary>Schema version of <see cref="Data"/>, so older events can still be read after the shape changes.</summary>
    public short SchemaVersion { get; private set; } = 1;
}

/// <summary>Names of the events that make up a dispute's timeline.</summary>
public static class DisputeEventTypes
{
    public const string Submitted = "DisputeSubmitted";
    public const string CaseClaimed = "CaseClaimed";
    public const string InformationRequested = "InformationRequested";
    public const string InformationProvided = "InformationProvided";
    public const string InformationRequestExpired = "InformationRequestExpired";
    public const string Withdrawn = "DisputeWithdrawn";
    public const string Upheld = "DisputeUpheld";
    public const string CreditApprovalRequested = "CreditApprovalRequested";
    public const string CreditApproved = "CreditApproved";
    public const string CreditRejected = "CreditRejected";
    public const string Declined = "DisputeDeclined";
    public const string Appealed = "DisputeAppealed";
    public const string Closed = "DisputeClosed";
    public const string ResolutionDateChanged = "ResolutionDateChanged";
    public const string HardshipDeclared = "HardshipDeclared";
    public const string HardshipRemoved = "HardshipRemoved";
    public const string AutomaticChecksCompleted = "AutomaticChecksCompleted";
    public const string EvidenceAdded = "EvidenceAdded";
}
