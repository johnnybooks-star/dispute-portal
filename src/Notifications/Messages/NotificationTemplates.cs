using System.Globalization;
using DisputePortal.Contracts.Disputes;

namespace DisputePortal.Notifications.Messages;

/// <summary>
/// What the client is told for each event, by SMS and push. Built from the reference and dates only: never the event's
/// <c>clientTitle</c>, never amounts, merchants or anything a person typed, and never the bank's name, because the demo
/// is not a real bank's product. Every message fits one SMS segment (160 characters). Bad news is never a one-word
/// verdict by text: the message says a decision was made, and the app explains it with an apology and the options.
/// </summary>
/// <remarks>
/// Some events send nothing, on purpose: steps inside the bank (a consultant picking up the case, a second person
/// asked to approve a refund), things the client just did themselves in the app (answering, withdrawing), and
/// hardship, which says the client cannot cover essentials and must never reach an outside provider (docs/events), and
/// the automatic checks at lodging, which the client sees on the confirmation screen straight away.
/// </remarks>
internal static class NotificationTemplates
{
    /// <summary>Event types that deliberately send nothing. Every other known type has a template.</summary>
    public static IReadOnlySet<string> Silent { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "CaseClaimed",
        "InformationProvided",
        "DisputeWithdrawn",
        "CreditApprovalRequested",
        "HardshipDeclared",
        "HardshipRemoved",
        "AutomaticChecksCompleted",
        "EvidenceAdded",
    };

    // South Africa keeps UTC+2 all year, so the client's calendar date needs no time zone database.
    private static readonly TimeSpan SouthAfricanTime = TimeSpan.FromHours(2);

    /// <summary>The message for the event, or null when it sends nothing.</summary>
    public static string? For(DisputeEventV1 dispute)
    {
        ArgumentNullException.ThrowIfNull(dispute);
        var reference = dispute.Reference;
        var due = Day(dispute.ResolutionDueAt);

        return dispute.EventType switch
        {
            "DisputeSubmitted" =>
                $"Thank you, we've received dispute {reference}. We'll resolve it by {due} and keep you updated in the app.",
            "InformationRequested" => dispute.AnswerDueAt is { } answerBy
                ? $"Dispute {reference}: we have a question that will help us resolve it. Please reply in the app by {Day(answerBy)}."
                : $"Dispute {reference}: we have a question that will help us resolve it. Please reply in the app.",
            "InformationRequestExpired" =>
                $"Dispute {reference}: we didn't hear back in time, so we've made a decision. Your options are explained in the app.",
            "ResolutionDateChanged" =>
                $"Dispute {reference}: we're sorry, we need a little more time and now expect to resolve it by {due}. The reason is in the app.",
            "DisputeUpheld" or "CreditApproved" => $"Good news: dispute {reference} was resolved in your favour. Details are in the app.",
            "DisputeDeclined" or "CreditRejected" =>
                $"Dispute {reference}: we've made a decision. We've explained it, and what you can do next, in the app.",
            "DisputeAppealed" => $"Thank you, we've received your appeal for dispute {reference}. We'll reply by {due}.",
            "DisputeClosed" when dispute.Outcome is "Refunded" or "Reversed" =>
                $"Dispute {reference} is closed and your refund has been made. Thank you for your patience.",
            "DisputeClosed" => $"Dispute {reference} is now closed. Details are in the app. Thank you for your patience.",
            _ => null,
        };
    }

    /// <summary>The client's calendar date, for example "20 January 2027".</summary>
    private static string Day(DateTimeOffset moment) =>
        moment.ToOffset(SouthAfricanTime).ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
}
