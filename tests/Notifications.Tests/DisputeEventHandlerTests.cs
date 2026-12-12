using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DisputePortal.Contracts;
using DisputePortal.Contracts.Disputes;
using DisputePortal.Notifications.Messages;
using Microsoft.EntityFrameworkCore;
using static DisputePortal.Notifications.Tests.NotificationTemplateTests;

namespace DisputePortal.Notifications.Tests;

/// <summary>
/// Handling events against the real database, as the service's own login: a repeat or a late event changes nothing,
/// and a message the service cannot read is refused before anything is saved.
/// </summary>
public sealed class DisputeEventHandlerTests(NotificationsDatabase database)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_event_records_one_message_per_channel_with_the_template_text()
    {
        var lodged = Event("DisputeSubmitted", disputeId: Guid.CreateVersion7());

        (await HandleAsync(lodged)).Outcome.ShouldBe(HandleOutcome.Notified);

        var sent = await NotificationsAsync(lodged.DisputeId);
        sent.Select(n => n.Channel).ShouldBe(["Push", "Sms"], ignoreOrder: true);
        sent.ShouldAllBe(n => n.Body == NotificationTemplates.For(lodged) && n.CustomerId == lodged.CustomerId);
    }

    [Fact]
    public async Task A_redelivered_event_changes_nothing()
    {
        var lodged = Event("DisputeSubmitted", disputeId: Guid.CreateVersion7());
        await HandleAsync(lodged);

        (await HandleAsync(lodged)).Outcome.ShouldBe(HandleOutcome.Duplicate);

        (await NotificationsAsync(lodged.DisputeId)).Count.ShouldBe(2);
    }

    [Fact]
    public async Task Two_consumers_racing_on_one_event_send_it_once()
    {
        // While partitions move between consumers the same event can be in two consumers at once. Whichever saves
        // second either sees the first one's record, or loses on a key or the progress row's version and is retried
        // by the consumer, at which point it sees the record. Either way the customer hears once.
        for (var round = 0; round < 10; round++)
        {
            var disputeId = Guid.CreateVersion7();
            await HandleAsync(Event("DisputeSubmitted", sequence: 1, disputeId: disputeId));
            var upheld = Event("DisputeUpheld", sequence: 2, disputeId: disputeId);

            var outcomes = await Task.WhenAll(HandleRetryingOnceAsync(upheld), HandleRetryingOnceAsync(upheld));

            outcomes.Order().ShouldBe([HandleOutcome.Notified, HandleOutcome.Duplicate]);
            (await NotificationsAsync(disputeId)).Count(n => n.MessageId == upheld.EventId).ShouldBe(2);
        }
    }

    [Fact]
    public async Task An_event_older_than_one_already_acted_on_is_recorded_but_not_sent()
    {
        // For example the relay's set-aside "we need more information", sent again after "resolved in your favour".
        var disputeId = Guid.CreateVersion7();
        await HandleAsync(Event("DisputeUpheld", sequence: 4, disputeId: disputeId, status: "Upheld"));

        (await HandleAsync(Event("InformationRequested", sequence: 3, disputeId: disputeId, status: "AwaitingClientInfo"))).Outcome
            .ShouldBe(HandleOutcome.Stale);

        (await NotificationsAsync(disputeId)).ShouldAllBe(n => n.EventType == "DisputeUpheld");
    }

    [Fact]
    public async Task A_gap_in_the_sequence_does_not_hold_later_events_back()
    {
        var disputeId = Guid.CreateVersion7();
        await HandleAsync(Event("DisputeSubmitted", sequence: 1, disputeId: disputeId));

        (await HandleAsync(Event("ResolutionDateChanged", sequence: 3, disputeId: disputeId))).Outcome.ShouldBe(HandleOutcome.Notified);
    }

    [Fact]
    public async Task Hardship_sends_nothing_and_does_not_hold_back_a_late_message_that_is_still_true()
    {
        // Hardship does not change the dispute's status, so "received" arriving after it is still true.
        var disputeId = Guid.CreateVersion7();

        (await HandleAsync(Event("HardshipDeclared", sequence: 2, disputeId: disputeId, status: "Submitted"))).Outcome
            .ShouldBe(HandleOutcome.NothingToSend);
        (await HandleAsync(Event("DisputeSubmitted", sequence: 1, disputeId: disputeId, status: "Submitted"))).Outcome
            .ShouldBe(HandleOutcome.Notified);

        (await NotificationsAsync(disputeId)).ShouldAllBe(n => n.EventType == "DisputeSubmitted");
    }

    [Fact]
    public async Task A_late_request_for_information_is_still_sent_while_the_dispute_waits_for_it()
    {
        // The relay set the request aside and sent it again after a later event that did not move the dispute on.
        var disputeId = Guid.CreateVersion7();
        await HandleAsync(Event("DisputeSubmitted", sequence: 1, disputeId: disputeId, status: "Submitted"));
        await HandleAsync(Event("HardshipDeclared", sequence: 3, disputeId: disputeId, status: "AwaitingClientInfo"));

        (await HandleAsync(Event("InformationRequested", sequence: 2, disputeId: disputeId, status: "AwaitingClientInfo"))).Outcome
            .ShouldBe(HandleOutcome.Notified);
    }

    [Fact]
    public async Task A_late_request_for_information_is_not_sent_once_the_client_has_withdrawn()
    {
        var disputeId = Guid.CreateVersion7();
        await HandleAsync(Event("DisputeWithdrawn", sequence: 3, disputeId: disputeId, status: "Withdrawn"));

        (await HandleAsync(Event("InformationRequested", sequence: 2, disputeId: disputeId, status: "AwaitingClientInfo"))).Outcome
            .ShouldBe(HandleOutcome.Stale);

        (await NotificationsAsync(disputeId)).ShouldBeEmpty();
    }

    [Fact]
    public async Task An_older_date_is_never_sent_after_a_newer_one()
    {
        // Both leave the dispute in review, so only the order of what the client was told can tell them apart.
        var disputeId = Guid.CreateVersion7();
        await HandleAsync(Event("ResolutionDateChanged", sequence: 5, disputeId: disputeId));

        (await HandleAsync(Event("ResolutionDateChanged", sequence: 4, disputeId: disputeId))).Outcome.ShouldBe(HandleOutcome.Stale);

        (await NotificationsAsync(disputeId)).Count.ShouldBe(2, "one SMS and one push, for the newer date only");
    }

    [Theory]
    [InlineData("reference", "DSP-2026-000123\u0000")]
    [InlineData("reference", "Dispute DSP-2026-000123 please call 0800 000 000 urgently about your account")]
    [InlineData("reference", "")]
    [InlineData("customerId", "00000000-0000-0000-0000-000000000000")]
    [InlineData("status", "")]
    [InlineData("status", "In Review; anything")]
    [InlineData("eventType", "Dispute Submitted\nfail: forged log line")]
    [InlineData("resolutionDueAt", "9999-12-31T23:00:00Z")]
    [InlineData("resolutionDueAt", "0001-01-01T00:00:00Z")]
    public async Task An_event_with_a_value_the_service_cannot_trust_is_refused_before_anything_is_saved(string property, string value)
    {
        // Well-formed JSON that would fail on every attempt (a date past the year 9999 in South African time, a null
        // character PostgreSQL refuses) or put something other than our template into an SMS.
        var json = JsonSerializer.SerializeToNode(Event("DisputeSubmitted", disputeId: Guid.CreateVersion7()), ContractJson.Options)!.AsObject();
        json[property] = JsonValue.Create(value);

        await using var db = database.CreateContext();
        var before = await db.ProcessedMessages.CountAsync(Token);

        var result = await new DisputeEventHandler(db, TimeProvider.System).HandleAsync(
            DisputeEventTopics.V1MessageType, Encoding.UTF8.GetBytes(json.ToJsonString()), Token);

        result.Outcome.ShouldBe(HandleOutcome.Unreadable);
        result.Reason.ShouldNotBeNull().ShouldContain(property);
        (await db.ProcessedMessages.CountAsync(Token)).ShouldBe(before);
    }

    [Fact]
    public void The_reason_given_for_an_unreadable_message_cannot_forge_a_log_line()
    {
        var reason = DisputeEventHandler.UnknownTypeReason("payments.v1\r\nfail: forged" + new string('x', 500));

        reason.ShouldNotContain("\n");
        reason.ShouldNotContain("\r");
        reason.Length.ShouldBeLessThanOrEqualTo(200);
    }

    [Theory]
    [InlineData(null, "{}")]
    [InlineData("payment-instruction.v1", "{}")]
    [InlineData(DisputeEventTopics.V1MessageType, "not json")]
    [InlineData(DisputeEventTopics.V1MessageType, "{\"eventType\":\"DisputeSubmitted\"}")]
    [InlineData(DisputeEventTopics.V1MessageType, "null")]
    public async Task A_message_the_service_cannot_read_is_refused_before_anything_is_saved(string? messageType, string body)
    {
        await using var db = database.CreateContext();
        var before = await db.ProcessedMessages.CountAsync(Token);

        var result = await new DisputeEventHandler(db, TimeProvider.System).HandleAsync(messageType, Encoding.UTF8.GetBytes(body), Token);

        result.Outcome.ShouldBe(HandleOutcome.Unreadable);
        result.Reason.ShouldNotBeNullOrEmpty();
        (await db.ProcessedMessages.CountAsync(Token)).ShouldBe(before);
    }

    private async Task<HandleResult> HandleAsync(DisputeEventV1 dispute)
    {
        await using var db = database.CreateContext();
        return await new DisputeEventHandler(db, TimeProvider.System).HandleAsync(
            DisputeEventTopics.V1MessageType, JsonSerializer.SerializeToUtf8Bytes(dispute, ContractJson.Options), Token);
    }

    /// <summary>What the consumer does: a save that loses a race is an exception, and the next attempt starts over.</summary>
    private async Task<HandleOutcome> HandleRetryingOnceAsync(DisputeEventV1 dispute)
    {
        try
        {
            return (await HandleAsync(dispute)).Outcome;
        }
        catch (DbUpdateException)
        {
            return (await HandleAsync(dispute)).Outcome;
        }
    }

    private async Task<List<Persistence.Notification>> NotificationsAsync(Guid disputeId)
    {
        await using var db = database.CreateContext();
        var events = await db.ProcessedMessages.Where(m => m.DisputeId == disputeId).Select(m => m.MessageId).ToListAsync(Token);
        return await db.Notifications.Where(n => events.Contains(n.MessageId)).ToListAsync(Token);
    }
}
