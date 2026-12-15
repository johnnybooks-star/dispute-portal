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
/// <para>
/// It works from a short list of plain phrases per reason, matched as whole words, so every suggestion can be
/// explained and tested, and the client's words never leave the bank. A phrase straight after "not", "never",
/// "didn't" and similar is ignored, so "I didn't cancel" is not read as a cancellation.
/// </para>
/// <para>
/// It only suggests: it never blocks a dispute, the client can keep their choice, and the consultant still decides.
/// It stays quiet when the words also fit the chosen reason, when two reasons are equally likely, when the better
/// reason doesn't apply to the transaction, and when it would return less money than the client's choice: nudging
/// a fraud victim to "tricked into paying" would cost them the provisional credit, and that call is the consultant's.
/// </para>
/// </remarks>
public static partial class ReasonCheck
{
    // Each phrase is a run of whole words; a word ending in * also matches longer words that start with it.
    // Phrases are written in lower case without apostrophes, the way the description is normalised.
    private static readonly (DisputeReason Reason, string[] Phrases)[] Signals =
    [
        (DisputeReason.CancelledRecurringStillCharged,
            ["i cancel*", "ive cancel*", "i have cancel*", "i had cancel*", "i already cancel*", "unsubscrib*",
                "cancelled my subscription", "cancelled my membership", "cancelled the subscription", "still being charged",
                "still charging", "still charged"]),
        (DisputeReason.DuplicateCharge,
            ["twice", "double charged", "charged double", "duplicate*", "two times", "charged two", "debited twice"]),
        (DisputeReason.GoodsOrServicesNotReceived,
            ["never arrived", "not arrived", "didnt arrive", "did not arrive", "never received", "not delivered",
                "never delivered", "didnt receive", "did not receive", "never got my order", "never came", "nothing arrived"]),
        (DisputeReason.IncorrectAmount,
            ["wrong amount", "overcharged", "over charged", "charged more than", "charged me more", "instead of"]),
        (DisputeReason.CashNotDispensed,
            ["no cash", "no money came out", "cash didnt", "cash did not", "didnt dispense", "did not dispense",
                "not dispensed", "didnt give me my cash", "did not give me my cash"]),
        (DisputeReason.AuthorisedPaymentScam,
            ["scam*", "tricked", "pretend*", "impersonat*", "fake bank", "fake account", "conned"]),
        (DisputeReason.UnauthorisedOrFraud,
            ["dont recognise", "do not recognise", "dont recognize", "do not recognize", "didnt make", "did not make",
                "wasnt me", "was not me", "stolen", "lost my card", "someone used", "never made", "never authorised",
                "didnt authorise", "did not authorise", "not authorised"]),
    ];

    // Words that turn the phrase after them around: "didn't cancel", "never unsubscribed".
    private static readonly HashSet<string> Negations =
        new(StringComparer.Ordinal) { "not", "never", "no", "didnt", "dont", "doesnt", "havent", "hasnt", "wasnt", "werent" };

    /// <summary>
    /// A better-fitting reason for the client's words, or null when their choice fits, nothing clearly points
    /// elsewhere, or the better reason doesn't apply or would return less money.
    /// </summary>
    /// <param name="chosen">The reason the client chose.</param>
    /// <param name="description">What the client wrote.</param>
    /// <param name="policy">The rules: which reasons apply to the channel, and how much each returns meanwhile.</param>
    /// <param name="channel">How the disputed money moved.</param>
    public static ReasonSuggestion? Suggest(DisputeReason chosen, string? description, DisputePolicy policy, TransactionChannel channel)
    {
        ArgumentNullException.ThrowIfNull(policy);

        // Text longer than a dispute allows can never be lodged, so it isn't read.
        if (string.IsNullOrWhiteSpace(description) || description.Length > Dispute.MaxDescriptionLength)
        {
            return null;
        }

        var words = Words(description);
        var scores = Signals.ToDictionary(s => s.Reason, s => s.Phrases.Count(p => Mentions(words, p)));

        // The client's own choice wins whenever their words fit it at all.
        if (scores[chosen] > 0)
        {
            return null;
        }

        var allowed = policy.ReasonsFor(channel);
        var credit = policy.RuleFor(chosen).ProvisionalCredit;
        var best = scores
            .Where(s => s.Value > 0 && allowed.Contains(s.Key) && policy.RuleFor(s.Key).ProvisionalCredit >= credit)
            .OrderByDescending(s => s.Value)
            .ToList();
        if (best.Count == 0 || (best.Count > 1 && best[0].Value == best[1].Value))
        {
            return null;
        }

        var reason = best[0].Key;
        return new ReasonSuggestion(reason,
            $"From what you've written, \"{ClientWording.ReasonLabel(reason)}\" may describe this better. Choosing the "
            + "closest reason helps us check the right records. If your choice is right, you can keep it.");
    }

    /// <summary>Whether the words contain the phrase, not straight after a negation.</summary>
    private static bool Mentions(string[] words, string phrase)
    {
        var parts = phrase.Split(' ');
        for (var start = 0; start + parts.Length <= words.Length; start++)
        {
            var matches = true;
            for (var k = 0; k < parts.Length && matches; k++)
            {
                var part = parts[k];
                var word = words[start + k];
                matches = part.EndsWith('*') ? word.StartsWith(part[..^1], StringComparison.Ordinal) : word == part;
            }

            var negated = start > 0 && Negations.Contains(words[start - 1]);
            if (matches && !negated)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Lower-case words, with apostrophes removed so "don't", "don’t" and "dont" read the same.</summary>
    private static string[] Words(string description) =>
        NotWordCharacters().Split(description.ToLowerInvariant().Replace("'", string.Empty, StringComparison.Ordinal)
                .Replace("’", string.Empty, StringComparison.Ordinal))
            .Where(w => w.Length > 0)
            .ToArray();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NotWordCharacters();
}
