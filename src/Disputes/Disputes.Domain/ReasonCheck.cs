using System.Text.RegularExpressions;

namespace DisputePortal.Disputes.Domain;

/// <summary>A reason that seems to fit the client's own words better than the one they chose, and how to say so.</summary>
/// <param name="Reason">The reason that seems to fit better.</param>
/// <param name="Message">What the client is told, kindly, with the choice left to them.</param>
public sealed record ReasonSuggestion(DisputeReason Reason, string Message);

/// <summary>
/// Checks that what a client wrote fits the reason they chose, and suggests a better one when their words clearly
/// point elsewhere: "I cancelled this subscription" under "I didn't make or authorise this payment", for example.
/// </summary>
/// <remarks>
/// It works from a short list of plain phrases per reason, so every suggestion can be explained and tested, and the
/// client's words never leave the bank. It only suggests: it never blocks a dispute, the client can keep their
/// choice, and the consultant still decides. It stays quiet when the words also fit the chosen reason, when two
/// reasons are equally likely, and when the better reason doesn't apply to the transaction.
/// </remarks>
public static partial class ReasonCheck
{
    // Phrases are matched against the description in lower case, with apostrophes removed and spaces collapsed, so
    // "Don't", "don’t" and "dont" all read the same.
    private static readonly (DisputeReason Reason, string[] Phrases)[] Signals =
    [
        (DisputeReason.CancelledRecurringStillCharged,
            ["cancel", "unsubscrib", "stopped my subscription", "ended my subscription", "still being charged", "still charging"]),
        (DisputeReason.DuplicateCharge,
            ["twice", "double", "duplicate", "two times", "charged two", "went through two", "same payment again"]),
        (DisputeReason.GoodsOrServicesNotReceived,
            ["never arrived", "not arrived", "didnt arrive", "did not arrive", "never received", "not delivered",
                "never delivered", "didnt receive", "did not receive", "never got my order", "service was never"]),
        (DisputeReason.IncorrectAmount,
            ["wrong amount", "overcharged", "over charged", "charged more", "too much", "instead of"]),
        (DisputeReason.CashNotDispensed,
            ["no cash", "no money came out", "cash didnt", "cash did not", "didnt dispense", "did not dispense",
                "not dispensed", "didnt give me my cash", "did not give me my cash"]),
        (DisputeReason.AuthorisedPaymentScam,
            ["scam", "tricked", "pretend", "impersonat", "fake bank", "fake account", "conned"]),
        (DisputeReason.UnauthorisedOrFraud,
            ["dont recognise", "do not recognise", "dont recognize", "do not recognize", "didnt make", "did not make",
                "not me", "stolen", "lost my card", "someone used", "never made", "wasnt me", "was not me"]),
    ];

    /// <summary>
    /// A better-fitting reason for the client's words, or null when their choice fits, nothing clearly points
    /// elsewhere, or the better reason doesn't apply to this transaction.
    /// </summary>
    /// <param name="chosen">The reason the client chose.</param>
    /// <param name="description">What the client wrote.</param>
    /// <param name="allowed">The reasons that apply to the transaction, from <see cref="DisputePolicy.ReasonsFor"/>.</param>
    public static ReasonSuggestion? Suggest(DisputeReason chosen, string? description, IReadOnlyCollection<DisputeReason> allowed)
    {
        ArgumentNullException.ThrowIfNull(allowed);
        // Text longer than a dispute allows can never be lodged, so it isn't read: the check can't be made to spend
        // time on an oversized body.
        if (string.IsNullOrWhiteSpace(description) || description.Length > Dispute.MaxDescriptionLength)
        {
            return null;
        }

        var text = Normalise(description);
        var scores = Signals.ToDictionary(s => s.Reason, s => s.Phrases.Count(p => text.Contains(p, StringComparison.Ordinal)));

        // The client's own choice wins whenever their words fit it at all.
        if (scores[chosen] > 0)
        {
            return null;
        }

        var best = scores.Where(s => s.Value > 0 && allowed.Contains(s.Key)).OrderByDescending(s => s.Value).ToList();
        if (best.Count == 0 || (best.Count > 1 && best[0].Value == best[1].Value))
        {
            return null;
        }

        var reason = best[0].Key;
        return new ReasonSuggestion(reason,
            $"From what you've written, \"{ClientWording.ReasonLabel(reason)}\" may describe this better. Choosing the "
            + "closest reason helps us check the right records. If your choice is right, you can keep it.");
    }

    private static string Normalise(string description) =>
        Spaces().Replace(description.ToLowerInvariant().Replace("'", string.Empty, StringComparison.Ordinal)
            .Replace("’", string.Empty, StringComparison.Ordinal), " ").Trim();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
