using System.Text;
using System.Text.RegularExpressions;
using DisputePortal.Contracts.Disputes;

namespace DisputePortal.Notifications.Messages;

/// <summary>
/// What an event must look like before this service acts on it. The producer is our own, but a value that would fail
/// on every attempt (a date beyond what the calendar can show, a character PostgreSQL refuses) would otherwise stop its
/// partition for good, and a value that is not what it claims to be must never reach an SMS. Such an event goes to the
/// dead-letter topic instead.
/// </summary>
internal static partial class DisputeEventRules
{
    public const int MaxStatusLength = 40;

    private const int MaxReasonLength = 200;

    // Promised dates are weeks away; anything outside this range is a broken event, not a real promise.
    private static readonly DateTimeOffset EarliestDate = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LatestDate = new(2100, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Why the event cannot be trusted, naming the property; or null when it can.</summary>
    public static string? Problem(DisputeEventV1 dispute)
    {
        ArgumentNullException.ThrowIfNull(dispute);

        if (dispute.EventId == Guid.Empty || dispute.DisputeId == Guid.Empty || dispute.Sequence < 1)
        {
            return "eventId, disputeId and sequence are required.";
        }

        if (dispute.CustomerId == Guid.Empty)
        {
            return "customerId is required.";
        }

        if (dispute.Reference is null || !Reference().IsMatch(dispute.Reference))
        {
            return "reference is not a dispute reference.";
        }

        if (dispute.EventType is null || !Name().IsMatch(dispute.EventType))
        {
            return "eventType is not an event name.";
        }

        if (dispute.Status is null || dispute.Status.Length > MaxStatusLength || !Name().IsMatch(dispute.Status))
        {
            return "status is not a status name.";
        }

        if (dispute.ResolutionDueAt < EarliestDate || dispute.ResolutionDueAt >= LatestDate)
        {
            return "resolutionDueAt is outside the range of a real promise.";
        }

        return null;
    }

    /// <summary>
    /// A reason that is safe to log and to send as a header: control characters, which could forge a log line, are
    /// replaced, and the length is capped.
    /// </summary>
    public static string SafeReason(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        var safe = new StringBuilder(Math.Min(reason.Length, MaxReasonLength));
        foreach (var character in reason.AsSpan(0, Math.Min(reason.Length, MaxReasonLength)))
        {
            safe.Append(char.IsControl(character) ? '?' : character);
        }

        return safe.ToString();
    }

    // DSP-2026-000123: the year and a number padded to six digits, which grows past six once it needs to.
    [GeneratedRegex(@"\ADSP-\d{4}-\d{6,10}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Reference();

    [GeneratedRegex(@"\A[A-Za-z]{1,60}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Name();
}
