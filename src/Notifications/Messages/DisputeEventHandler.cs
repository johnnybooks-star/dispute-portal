using System.Text.Json;
using DisputePortal.Contracts;
using DisputePortal.Contracts.Disputes;
using DisputePortal.Notifications.Persistence;
using DisputePortal.Notifications.Sending;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace DisputePortal.Notifications.Messages;

/// <summary>What handling one message came to.</summary>
internal enum HandleOutcome
{
    /// <summary>The client was sent a message.</summary>
    Notified,

    /// <summary>A known event that deliberately sends nothing.</summary>
    NothingToSend,

    /// <summary>
    /// Arrived late and no longer true: the dispute has moved on from the status it describes, or the client has
    /// already been told something newer. Recorded, and nothing is sent.
    /// </summary>
    Stale,

    /// <summary>Handled before: a redelivery. Nothing happens.</summary>
    Duplicate,

    /// <summary>Not a message this service can read. It goes to the dead-letter topic.</summary>
    Unreadable,
}

/// <summary>The outcome, and for an unreadable message, why.</summary>
internal sealed record HandleResult(HandleOutcome Outcome, string? Reason = null);

/// <summary>
/// Handles one dispute event: records it, moves the dispute's progress on, and writes the client's messages to the
/// outbox, all in one transaction. Delivery from Kafka is at least once; the record of handled events makes a repeat
/// do nothing. The messages are sent afterwards by <see cref="NotificationSender"/>, so a slow provider never holds up
/// reading events.
/// </summary>
internal sealed class DisputeEventHandler(NotificationsDbContext db, TimeProvider clock, SendSignal? sendSignal = null)
{
    public static readonly string[] Channels = ["Sms", "Push"];

    internal static string UnknownTypeReason(string? messageType) =>
        DisputeEventRules.SafeReason($"Unknown message type '{messageType}'.");

    public async Task<HandleResult> HandleAsync(string? messageType, byte[] value, CancellationToken cancellationToken)
    {
        if (messageType != DisputeEventTopics.V1MessageType)
        {
            return new HandleResult(HandleOutcome.Unreadable, UnknownTypeReason(messageType));
        }

        DisputeEventV1? dispute;
        try
        {
            dispute = JsonSerializer.Deserialize<DisputeEventV1>(value, ContractJson.Options);
        }
        catch (JsonException exception)
        {
            return new HandleResult(
                HandleOutcome.Unreadable,
                DisputeEventRules.SafeReason($"Not valid JSON for {DisputeEventTopics.V1MessageType}: {exception.Message}"));
        }

        if (dispute is null)
        {
            return new HandleResult(HandleOutcome.Unreadable, $"Empty message for {DisputeEventTopics.V1MessageType}.");
        }

        if (DisputeEventRules.Problem(dispute) is { } problem)
        {
            return new HandleResult(HandleOutcome.Unreadable, problem);
        }

        if (await db.ProcessedMessages.AnyAsync(m => m.MessageId == dispute.EventId, cancellationToken))
        {
            return new HandleResult(HandleOutcome.Duplicate);
        }

        var now = clock.GetUtcNow();
        var progress = await db.DisputeProgress.SingleOrDefaultAsync(p => p.DisputeId == dispute.DisputeId, cancellationToken);
        var newest = progress is null || dispute.Sequence > progress.LastSequence;

        // A late message is sent only while it is still true: nothing since has moved the dispute out of the status
        // it describes (hardship or a date change do not; a decision or a withdrawal do), and the client has not been
        // told anything newer.
        var stillTrue = newest || (dispute.Status == progress!.LatestStatus && dispute.Sequence > progress.LastNotifiedSequence);
        var template = NotificationTemplates.For(dispute);
        var body = stillTrue ? template : null;
        var outcome = template is null ? HandleOutcome.NothingToSend : stillTrue ? HandleOutcome.Notified : HandleOutcome.Stale;

        db.ProcessedMessages.Add(new ProcessedMessage
        {
            MessageId = dispute.EventId,
            DisputeId = dispute.DisputeId,
            Sequence = dispute.Sequence,
            Outcome = outcome.ToString(),
            ProcessedAt = now,
        });

        if (progress is null)
        {
            progress = new DisputeProgress { DisputeId = dispute.DisputeId };
            db.DisputeProgress.Add(progress);
        }

        if (newest)
        {
            progress.LastSequence = dispute.Sequence;
            progress.LatestStatus = dispute.Status;
        }

        if (body is not null)
        {
            progress.LastNotifiedSequence = Math.Max(progress.LastNotifiedSequence, dispute.Sequence);
        }

        progress.UpdatedAt = now;

        if (body is not null)
        {
            foreach (var channel in Channels)
            {
                db.Notifications.Add(new Notification
                {
                    Id = Guid.CreateVersion7(now),
                    MessageId = dispute.EventId,
                    CustomerId = dispute.CustomerId,
                    Reference = dispute.Reference,
                    EventType = dispute.EventType,
                    Channel = channel,
                    Body = body,
                    CreatedAt = now,
                    NextAttemptAt = now,
                });
            }
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: "pk_processed_messages",
        })
        {
            // Another consumer handled the same event first, as can happen while partitions move between consumers.
            return new HandleResult(HandleOutcome.Duplicate);
        }

        if (body is not null)
        {
            sendSignal?.Notify();
        }

        return new HandleResult(outcome);
    }
}
