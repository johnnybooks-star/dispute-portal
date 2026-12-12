using System.Globalization;
using DisputePortal.Contracts.Disputes;

namespace DisputePortal.Notifications.Messages;

/// <summary>
/// What the client is told for each event, by SMS and push. Built from the reference and dates only: never the event's
/// <c>clientTitle</c>, never amounts, merchants or anything a person typed, and never the bank's name, because the demo
/// is not a real bank's product. Every message fits one SMS segment (160 characters).
/// </summary>
/// <remarks>
/// Some events send nothing, on purpose: steps inside the bank (a consultant picking up the case, a second person
/// asked to approve a refund), things the client just did themselves in the app (answering, withdrawing), and
/// hardship, which says the client cannot cover essentials and must never reach an outside provider (docs/events).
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
            "DisputeSubmitted" => $"Dispute {reference} received. We will resolve it by {due}. Follow it in the app.",
            "InformationRequested" => $"Dispute {reference}: we need more information from you. Please answer in the app.",
            "InformationRequestExpired" =>
                $"Dispute {reference}: we did not receive your answer in time, so it was declined. Details are in the app.",
            "ResolutionDateChanged" => $"Dispute {reference}: we now expect to resolve it by {due}. The reason is in the app.",
            "DisputeUpheld" or "CreditApproved" => $"Dispute {reference} was resolved in your favour. Details are in the app.",
            "DisputeDeclined" or "CreditRejected" =>
                $"Dispute {reference}: we have made a decision. The reasons and what you can do next are in the app.",
            "DisputeAppealed" => $"We received your appeal for dispute {reference}. We will reply by {due}.",
            "DisputeClosed" when dispute.Outcome is "Refunded" or "Reversed" =>
                $"Dispute {reference} is closed and your refund has been made.",
            "DisputeClosed" => $"Dispute {reference} is now closed. Details are in the app.",
            _ => null,
        };
    }

    /// <summary>The client's calendar date, for example "20 January 2027".</summary>
    private static string Day(DateTimeOffset moment) =>
        moment.ToOffset(SouthAfricanTime).ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
}
