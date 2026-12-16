using System.Text.RegularExpressions;
using DisputePortal.Contracts.Disputes;
using DisputePortal.Notifications.Messages;

namespace DisputePortal.Notifications.Tests;

/// <summary>What the client is told, and what they are deliberately not told.</summary>
public sealed partial class NotificationTemplateTests
{
    [Theory]
    [InlineData("DisputeSubmitted")]
    [InlineData("InformationRequested")]
    [InlineData("InformationRequestExpired")]
    [InlineData("ResolutionDateChanged")]
    [InlineData("DisputeUpheld")]
    [InlineData("CreditApproved")]
    [InlineData("DisputeDeclined")]
    [InlineData("CreditRejected")]
    [InlineData("DisputeAppealed")]
    [InlineData("DisputeClosed")]
    public void Each_message_names_the_dispute_fits_one_sms_and_says_nothing_else(string eventType)
    {
        var message = NotificationTemplates.For(Event(eventType)).ShouldNotBeNull();

        // The longest reference the service accepts still fits, so a valid event can never break the database's limit.
        NotificationTemplates.For(Event(eventType) with { Reference = "DSP-2026-9999999999" }).ShouldNotBeNull()
            .Length.ShouldBeLessThanOrEqualTo(160);

        message.ShouldContain("DSP-2026-000123");
        message.Length.ShouldBeLessThanOrEqualTo(160);
        message.ShouldNotContain(Event(eventType).ClientTitle);
        message.ShouldNotContain("Capitec", Case.Insensitive);
        RandAmount().IsMatch(message).ShouldBeFalse("no amount in rand");
    }

    [Theory]
    [InlineData("HardshipDeclared")]
    [InlineData("HardshipRemoved")]
    [InlineData("AutomaticChecksCompleted")]
    [InlineData("EvidenceAdded")]
    [InlineData("CaseClaimed")]
    [InlineData("CreditApprovalRequested")]
    [InlineData("InformationProvided")]
    [InlineData("DisputeWithdrawn")]
    public void Hardship_internal_steps_and_the_client_s_own_actions_send_nothing(string eventType) =>
        NotificationTemplates.For(Event(eventType)).ShouldBeNull();

    [Theory]
    [InlineData("DisputeDeclined")]
    [InlineData("CreditRejected")]
    [InlineData("InformationRequestExpired")]
    public void Bad_news_is_never_a_one_word_verdict_by_text_message(string eventType)
    {
        // A decline is explained, with an apology and the client's options, in the app. A text that just says
        // "declined" arrives without any of that, so it only says a decision was made and where to read it.
        var message = NotificationTemplates.For(Event(eventType)).ShouldNotBeNull();

        message.ShouldNotContain("declined", Case.Insensitive);
        message.ShouldContain("in the app");
    }

    [Fact]
    public void A_question_says_by_when_to_answer_because_no_answer_means_a_decline()
    {
        var message = NotificationTemplates.For(Event("InformationRequested") with
        {
            AnswerDueAt = new DateTimeOffset(2026, 12, 21, 21, 59, 0, TimeSpan.Zero),
        });

        message.ShouldBe("Dispute DSP-2026-000123: we have a question that will help us resolve it. Please reply in the app by 21 December 2026.");
    }

    [Fact]
    public void Dates_are_the_client_s_calendar_day_in_south_african_time()
    {
        // 22:00 UTC is already midnight, the next day, in South Africa.
        var message = NotificationTemplates.For(Event("DisputeSubmitted") with
        {
            ResolutionDueAt = new DateTimeOffset(2027, 1, 20, 22, 0, 0, TimeSpan.Zero),
        });

        message.ShouldNotBeNull().ShouldContain("by 21 January 2027");
    }

    [Theory]
    [InlineData("Refunded", "your refund has been made")]
    [InlineData("Reversed", "your refund has been made")]
    [InlineData("Declined", "is now closed")]
    [InlineData(null, "is now closed")]
    public void A_closed_dispute_says_whether_money_came_back(string? outcome, string expected) =>
        NotificationTemplates.For(Event("DisputeClosed") with { Outcome = outcome }).ShouldNotBeNull().ShouldContain(expected);

    [Fact]
    public void Every_documented_event_type_has_a_deliberate_decision()
    {
        // A new event type must be given a template or put on the silent list on purpose, never sent by accident.
        var documented = DocumentedEventTypes();

        documented.ShouldNotBeEmpty();
        documented.Where(type => NotificationTemplates.For(Event(type)) is null && !NotificationTemplates.Silent.Contains(type))
            .ShouldBeEmpty();
        NotificationTemplates.Silent.Where(type => NotificationTemplates.For(Event(type)) is not null).ShouldBeEmpty();
    }

    internal static DisputeEventV1 Event(
        string eventType, int sequence = 1, Guid? disputeId = null, Guid? eventId = null, string status = "InReview") => new(
        EventId: eventId ?? Guid.CreateVersion7(),
        EventType: eventType,
        DisputeId: disputeId ?? Guid.Parse("0193f1a2-5a1e-7000-8000-00000000a001"),
        Reference: "DSP-2026-000123",
        CustomerId: Guid.Parse("0193f1a2-5a1e-7000-8000-00000000d001"),
        Sequence: sequence,
        Status: status,
        Outcome: null,
        ResolutionDueAt: new DateTimeOffset(2027, 1, 11, 10, 0, 0, TimeSpan.Zero),
        ClientTitle: "Title the client sees on the timeline",
        Channel: "Online",
        OccurredAt: new DateTimeOffset(2026, 12, 12, 8, 0, 0, TimeSpan.Zero));

    private static List<string> DocumentedEventTypes()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "DisputePortal.slnx")))
        {
            root = root.Parent;
        }

        var guide = File.ReadAllText(Path.Combine(root!.FullName, "docs", "events", "README.md"));
        var table = guide[guide.IndexOf("## Event types", StringComparison.Ordinal)..];
        table = table[..table.IndexOf("\n## ", 3, StringComparison.Ordinal)];
        return [.. TableRow().Matches(table).Select(match => match.Groups["type"].Value)];
    }

    [GeneratedRegex(@"^\| `(?<type>[A-Z][A-Za-z]+)` \|", RegexOptions.Multiline)]
    private static partial Regex TableRow();

    [GeneratedRegex(@"\bR\s?\d")]
    private static partial Regex RandAmount();
}
