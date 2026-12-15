using System.Globalization;

namespace DisputePortal.Disputes.Domain;

/// <summary>
/// The checks the system runs on the client's own transactions when a dispute is lodged, so the evidence is gathered
/// before a consultant picks the dispute up, and the client can see what was looked at.
/// </summary>
/// <remarks>
/// Only checks that can help the client's case are run. For a payment the client says they didn't make, finding
/// earlier payments to the same merchant could read as an accusation, so that is left to the consultant. The wording
/// states what was found and what happens next, never a decision: the consultant still decides.
/// </remarks>
public static class AutomaticChecks
{
    /// <summary>How far either side of the disputed payment a second identical payment counts as a duplicate.</summary>
    public static readonly TimeSpan DuplicateWindow = TimeSpan.FromDays(3);

    /// <summary>What the checks found, worded for the client, or null when the reason has no check to run.</summary>
    /// <param name="disputed">The transaction being disputed.</param>
    /// <param name="reason">The reason the client gave.</param>
    /// <param name="history">The client's recent transactions, which may include the disputed one.</param>
    public static string? For(TransactionSnapshot disputed, DisputeReason reason, IReadOnlyList<TransactionSnapshot> history)
    {
        ArgumentNullException.ThrowIfNull(disputed);
        ArgumentNullException.ThrowIfNull(history);

        var others = history
            .Where(t => t.TransactionId != disputed.TransactionId
                && t.Direction == TransactionDirection.Debit
                && string.Equals(t.MerchantName, disputed.MerchantName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        return reason switch
        {
            DisputeReason.DuplicateCharge => Duplicate(disputed, others),
            DisputeReason.CancelledRecurringStillCharged => Recurring(disputed, others),
            _ => null,
        };
    }

    private static string Duplicate(TransactionSnapshot disputed, List<TransactionSnapshot> others)
    {
        var twin = others
            .Where(t => t.Amount == disputed.Amount && (t.OccurredAt - disputed.OccurredAt).Duration() <= DuplicateWindow)
            .OrderBy(t => (t.OccurredAt - disputed.OccurredAt).Duration())
            .FirstOrDefault();

        return twin is not null
            ? $"We found another payment for the same amount to {disputed.MerchantName} on {Day(twin.OccurredAt)}. "
                + "We've added it to your dispute, so you don't need to send it to us."
            : $"We looked for a second payment for the same amount to {disputed.MerchantName} around the same date and "
                + "didn't find one in your accounts. A consultant will check the merchant's records.";
    }

    private static string Recurring(TransactionSnapshot disputed, List<TransactionSnapshot> others)
    {
        var earlier = others.Where(t => t.OccurredAt < disputed.OccurredAt).OrderByDescending(t => t.OccurredAt).ToList();
        const string NextStep = "A consultant will ask the merchant for its record of your cancellation.";

        return earlier.Count switch
        {
            0 => $"This is the only payment to {disputed.MerchantName} we can see in your recent transactions. {NextStep}",
            1 => $"We found an earlier payment to {disputed.MerchantName} on {Day(earlier[0].OccurredAt)}, which shows "
                + $"it's a regular payment. {NextStep}",
            var count => string.Create(CultureInfo.InvariantCulture,
                $"We found {count} earlier payments to {disputed.MerchantName}, the latest on {Day(earlier[0].OccurredAt)}, "
                + $"which shows it's a regular payment. {NextStep}"),
        };
    }

    /// <summary>The client's calendar date, for example "7 December 2026".</summary>
    private static string Day(DateTimeOffset moment) =>
        SouthAfricanCalendar.DateOf(moment).ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
}
