using System.Text;
using System.Text.Json;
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
        await HandleAsync(Event("DisputeUpheld", sequence: 4, disputeId: disputeId));

        (await HandleAsync(Event("InformationRequested", sequence: 3, disputeId: disputeId))).Outcome.ShouldBe(HandleOutcome.Stale);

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
    public async Task Hardship_moves_the_dispute_on_but_sends_nothing()
    {
        var disputeId = Guid.CreateVersion7();

        (await HandleAsync(Event("HardshipDeclared", sequence: 2, disputeId: disputeId))).Outcome.ShouldBe(HandleOutcome.NothingToSend);
        (await HandleAsync(Event("DisputeSubmitted", sequence: 1, disputeId: disputeId))).Outcome
            .ShouldBe(HandleOutcome.Stale, "the dispute's progress moved past it");

        (await NotificationsAsync(disputeId)).ShouldBeEmpty();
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
