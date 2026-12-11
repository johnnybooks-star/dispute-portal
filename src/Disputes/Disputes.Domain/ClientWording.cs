using System.Globalization;

namespace DisputePortal.Disputes.Domain;

/// <summary>
/// What a declined dispute is based on, in words the client can follow: the reasons, and the evidence that was looked
/// at. Both are shown to the client, so a decline never arrives as a bare "no".
/// </summary>
/// <param name="Reasons">Why the dispute was declined.</param>
/// <param name="Considered">What was looked at to reach the decision, for example the merchant's records.</param>
public sealed record DeclineExplanation(string Reasons, string Considered);

/// <summary>The independent body a client can go to once the bank's decision is final.</summary>
/// <param name="Name">The ombud's name as clients know it.</param>
/// <param name="Website">The ombud's website.</param>
/// <param name="Phone">The ombud's phone number.</param>
public sealed record OmbudContact(string Name, string Website, string Phone);

/// <summary>
/// The single source of the "what happens next" wording that goes with every decision and every closure. The app, the
/// agent workbench and notifications all show the text recorded on the timeline, so they can never contradict each
/// other, and the bank can later prove exactly what the client was told.
/// </summary>
public static class ClientWording
{
    public const string Refunded = "The money is back in your account. There is nothing more you need to do.";

    public const string Withdrawn =
        "You withdrew this dispute. You can lodge it again while the transaction is still within the time limit.";

    /// <summary>Why a dispute is declined when the client did not answer a question in time.</summary>
    public const string UnansweredReasons =
        "We asked you for more information and didn't receive it by the date we gave, so we couldn't confirm your claim.";

    /// <summary>What was considered when a dispute is declined because a question went unanswered.</summary>
    public const string UnansweredConsidered = "What you told us when you lodged the dispute, and the transaction details.";

    /// <summary>How each reason is offered to the client, in the app and in the terms.</summary>
    public static string ReasonLabel(DisputeReason reason) => reason switch
    {
        DisputeReason.UnauthorisedOrFraud => "I didn't make or authorise this payment",
        DisputeReason.DuplicateCharge => "I was charged twice",
        DisputeReason.IncorrectAmount => "I was charged the wrong amount",
        DisputeReason.GoodsOrServicesNotReceived => "I didn't receive what I paid for",
        DisputeReason.CancelledRecurringStillCharged => "I cancelled, but I'm still being charged",
        DisputeReason.CashNotDispensed => "The ATM didn't give me my cash",
        DisputeReason.AuthorisedPaymentScam => "I was tricked into paying someone",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
    };

    /// <summary>The status as the client sees it. Internal steps, such as waiting for a supervisor, are not exposed.</summary>
    public static string StatusLabel(DisputeStatus status) => status switch
    {
        DisputeStatus.Submitted => "Received",
        DisputeStatus.InReview or DisputeStatus.PendingApproval => "Being reviewed",
        DisputeStatus.AwaitingClientInfo => "Waiting for your answer",
        DisputeStatus.Upheld => "Resolved in your favour",
        DisputeStatus.Declined => "Declined",
        DisputeStatus.Appealed => "Appeal received",
        DisputeStatus.Withdrawn => "Withdrawn",
        DisputeStatus.Closed => "Closed",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
    };

    /// <summary>
    /// The timeline heading for an event, as the client sees it. Internal steps are worded from the client's side: a
    /// supervisor approving a credit is shown as the dispute being resolved.
    /// </summary>
    public static string EventTitle(string eventType) => eventType switch
    {
        DisputeEventTypes.Submitted => "Dispute lodged",
        DisputeEventTypes.CaseClaimed => "A consultant is reviewing your dispute",
        DisputeEventTypes.InformationRequested => "We asked you a question",
        DisputeEventTypes.InformationProvided => "You answered our question",
        DisputeEventTypes.InformationRequestExpired => "Declined: we didn't receive your answer in time",
        DisputeEventTypes.Withdrawn => "You withdrew the dispute",
        DisputeEventTypes.Upheld or DisputeEventTypes.CreditApproved => "Resolved in your favour",
        DisputeEventTypes.CreditApprovalRequested => "A second person is checking the refund",
        DisputeEventTypes.CreditRejected or DisputeEventTypes.Declined => "Dispute declined",
        DisputeEventTypes.Appealed => "Appeal received",
        DisputeEventTypes.Closed => "Dispute closed",
        DisputeEventTypes.ResolutionDateChanged => "Resolution date changed",
        DisputeEventTypes.HardshipDeclared => "Marked as urgent: you can't cover essentials",
        DisputeEventTypes.HardshipRemoved => "No longer marked as urgent",
        _ => "Update",
    };

    /// <summary>After a first decline: how to appeal, and by when.</summary>
    public static string AppealPossible(DateOnly lastDayToAppeal) => string.Create(CultureInfo.InvariantCulture,
        $"If you disagree, you can appeal by {lastDayToAppeal:d MMMM yyyy}. Someone who was not involved in this decision will review it.");

    /// <summary>A final decision: the bank has nothing more to add, so the client is pointed to the independent ombud.</summary>
    public static string FinalDecision(OmbudContact ombud)
    {
        ArgumentNullException.ThrowIfNull(ombud);
        return $"This is our final decision. If you disagree, you can ask the {ombud.Name} to review it free of charge: "
            + $"{ombud.Website} or {ombud.Phone}.";
    }
}
