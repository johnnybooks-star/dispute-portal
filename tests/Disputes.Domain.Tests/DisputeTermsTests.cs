using System.Globalization;

namespace DisputePortal.Disputes.Domain.Tests;

/// <summary>
/// The client terms (docs/legal/terms-and-conditions.md) quote the rules the system applies. If a rule changed and the
/// terms did not, the bank would promise one thing and do another, so the build fails until both agree.
/// </summary>
public sealed class DisputeTermsTests
{
    private static readonly DisputePolicyOptions Rules = new();

    private static readonly string Terms = File.ReadAllText(RepoPath("docs", "legal", "terms-and-conditions.md"));

    // How the terms name things for clients.
    private static readonly Dictionary<TransactionChannel, string> TimeLimitRows = new()
    {
        [TransactionChannel.Card] = "Card payments",
        [TransactionChannel.Eft] = "EFT payments",
        [TransactionChannel.Atm] = "ATM withdrawals",
        [TransactionChannel.DebitOrder] = "Debit orders",
    };

    private static readonly (TransactionChannel Channel, string Name)[] ChannelNames =
    [
        (TransactionChannel.Card, "card"),
        (TransactionChannel.Eft, "EFT"),
        (TransactionChannel.DebitOrder, "debit order"),
        (TransactionChannel.Atm, "ATM"),
    ];

    private static readonly Dictionary<ProvisionalCredit, string> CreditLabels = new()
    {
        [ProvisionalCredit.Full] = "The full amount",
        [ProvisionalCredit.Difference] = "The difference",
        [ProvisionalCredit.None] = "None",
    };

    [Fact]
    public void The_time_limit_for_each_channel_matches_the_rules()
    {
        foreach (var (channel, days) in Rules.DisputeWindowDays)
        {
            Terms.ShouldContain($"| {TimeLimitRows[channel]} | {days} days |", customMessage: channel.ToString());
        }
    }

    [Fact]
    public void Each_reason_its_channels_resolution_time_and_provisional_credit_match_the_rules()
    {
        foreach (var (reason, rule) in Rules.Reasons)
        {
            var row = $"| {ClientWording.ReasonLabel(reason)} | {AppliesTo(rule.Channels)} | {rule.ResolutionDays} days | {CreditLabels[rule.ProvisionalCredit]} |";
            Terms.ShouldContain(row, customMessage: reason.ToString());
        }
    }

    [Fact]
    public void The_key_numbers_match_the_rules()
    {
        var threshold = (Rules.ApprovalThresholdCents / 100).ToString("N0", CultureInfo.InvariantCulture);

        Terms.ShouldContain($"| Answer a question from us | {Rules.ClientInfoResponseBusinessDays} business days |");
        Terms.ShouldContain($"| Appeal a declined dispute | {Rules.AppealWindowDays} days |");
        Terms.ShouldContain($"| Credits above this amount are approved by a second person | R{threshold} |");
        Terms.ShouldContain($"| Most we can move your resolution date | {Rules.MaxResolutionDateMoveDays} days |");
    }

    [Fact]
    public void The_ombud_details_given_on_a_final_decision_match_the_terms()
    {
        // Final decisions quote these details to the client, so they must be the ones the terms publish.
        Terms.ShouldContain(Rules.Ombud.Name);
        Terms.ShouldContain($"| Website | {Rules.Ombud.Website} |");
        Terms.ShouldContain($"| Phone | {Rules.Ombud.Phone} |");
    }

    [Fact]
    public void The_number_the_app_gives_for_calling_us_is_the_one_in_the_terms() =>
        Terms.ShouldContain($"please call us on {Rules.ContactPhone}", Case.Insensitive);

    [Fact]
    public void Every_reason_and_channel_has_client_wording()
    {
        // Adding a reason, status or channel without client wording fails here first, with a clear message. The app
        // shows the same labels, so the terms and the screens cannot disagree.
        Enum.GetValues<DisputeReason>().ShouldAllBe(reason => !string.IsNullOrWhiteSpace(ClientWording.ReasonLabel(reason)));
        Enum.GetValues<DisputeStatus>().ShouldAllBe(status => !string.IsNullOrWhiteSpace(ClientWording.StatusLabel(status)));
        Rules.DisputeWindowDays.Keys.ShouldAllBe(channel => TimeLimitRows.ContainsKey(channel));
    }

    [Fact]
    public void Every_timeline_event_has_a_heading_written_for_the_client()
    {
        var eventTypes = typeof(DisputeEventTypes).GetFields()
            .Where(f => f.IsLiteral)
            .Select(f => (string)f.GetRawConstantValue()!);

        eventTypes.ShouldAllBe(type => ClientWording.EventTitle(type) != "Update");
    }

    /// <summary>"Card, EFT, debit order": the channels in a fixed order, as the terms list them.</summary>
    private static string AppliesTo(IReadOnlySet<TransactionChannel> channels)
    {
        var names = string.Join(", ", ChannelNames.Where(c => channels.Contains(c.Channel)).Select(c => c.Name));
        return char.ToUpperInvariant(names[0]) + names[1..];
    }

    private static string RepoPath(params string[] parts)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DisputePortal.slnx")))
        {
            directory = directory.Parent;
        }

        return Path.Combine([directory?.FullName ?? throw new DirectoryNotFoundException("Repository root not found."), .. parts]);
    }
}
