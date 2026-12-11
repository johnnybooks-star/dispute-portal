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
