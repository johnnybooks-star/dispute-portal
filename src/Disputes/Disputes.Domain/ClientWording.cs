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
/// <remarks>
/// The tone is warm and plain: someone disputing a payment is often worried about money. Bad news starts with an
/// apology and always ends with what the client can still do. We thank the client for their time, and we never word a
/// step as the client's fault.
/// </remarks>
public static class ClientWording
{
    public const string Refunded = "Good news: the money is back in your account. There's nothing more you need to do.";

    public const string Withdrawn =
        "You withdrew this dispute. If you change your mind, you can lodge it again while the transaction is still within "
        + "the time limit.";

    /// <summary>Why a dispute is declined when the client did not answer a question in time.</summary>
    public const string UnansweredReasons =
        "We asked you a question to help us look into your claim, and we hadn't heard back by the date we gave. Without "
        + "your answer, we didn't have enough to confirm it.";

    /// <summary>What was considered when a dispute is declined because a question went unanswered.</summary>
    public const string UnansweredConsidered = "Everything you told us when you lodged the dispute, and the transaction details.";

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
        DisputeStatus.InReview or DisputeStatus.PendingApproval => "We're looking into it",
        DisputeStatus.AwaitingClientInfo => "Waiting to hear from you",
        DisputeStatus.Upheld => "Resolved in your favour",
        DisputeStatus.Declined => "Not in your favour",
        DisputeStatus.Appealed => "Reviewing your appeal",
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
        DisputeEventTypes.Submitted => "We received your dispute",
        DisputeEventTypes.CaseClaimed => "A consultant is looking into your dispute",
        DisputeEventTypes.InformationRequested => "We asked for a little more information",
        DisputeEventTypes.InformationProvided => "Thank you for your answer",
        DisputeEventTypes.InformationRequestExpired => "We didn't hear back in time",
        DisputeEventTypes.Withdrawn => "You withdrew the dispute",
        DisputeEventTypes.Upheld or DisputeEventTypes.CreditApproved => "Resolved in your favour",
        DisputeEventTypes.CreditApprovalRequested => "We're doing a final check on your refund",
        DisputeEventTypes.CreditRejected or DisputeEventTypes.Declined => "We couldn't resolve this in your favour",
        DisputeEventTypes.Appealed => "We received your appeal",
        DisputeEventTypes.Closed => "Dispute closed",
        DisputeEventTypes.ResolutionDateChanged => "We need a little more time",
        DisputeEventTypes.HardshipDeclared => "Marked as urgent, so we'll deal with it first",
        DisputeEventTypes.HardshipRemoved => "No longer marked as urgent",
        DisputeEventTypes.AutomaticChecksCompleted => "We checked your transactions",
        _ => "Update",
    };

    /// <summary>After a first decline: an apology, then how to appeal, and by when.</summary>
    public static string AppealPossible(DateOnly lastDayToAppeal) => string.Create(CultureInfo.InvariantCulture,
        $"We're sorry this isn't the outcome you hoped for. If you'd like us to look again, you can appeal by "
        + $"{lastDayToAppeal:d MMMM yyyy}, and someone who wasn't involved in this decision will review it.");

    /// <summary>
    /// A final decision: the bank has nothing more to add, so the client is pointed, kindly, to the independent ombud.
    /// </summary>
    public static string FinalDecision(OmbudContact ombud)
    {
        ArgumentNullException.ThrowIfNull(ombud);
        return "We're sorry we couldn't help more with this. This is our final decision, but you don't have to leave it "
            + $"there: the {ombud.Name} can review it independently and free of charge, at {ombud.Website} or {ombud.Phone}.";
    }

    /// <summary>
    /// Closing a dispute whose decline is final. It follows the decision on the same timeline, so it does not repeat
    /// the apology; it says the case is closed and keeps the ombud's details where the client will look last.
    /// </summary>
    public static string ClosedAfterFinalDecision(OmbudContact ombud)
    {
        ArgumentNullException.ThrowIfNull(ombud);
        return $"Your dispute is now closed. If you still disagree with our decision, the {ombud.Name} can review it "
            + $"independently and free of charge, at {ombud.Website} or {ombud.Phone}.";
    }
}
