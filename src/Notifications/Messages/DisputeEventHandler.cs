using System.Text.Json;
using DisputePortal.Contracts;
using DisputePortal.Contracts.Disputes;
using DisputePortal.Notifications.Persistence;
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

    /// <summary>Older than an event already acted on for the dispute, so too old to tell the client about.</summary>
    Stale,

    /// <summary>Handled before: a redelivery. Nothing happens.</summary>
    Duplicate,

    /// <summary>Not a message this service can read. It goes to the dead-letter topic.</summary>
    Unreadable,
}

/// <summary>The outcome, and for an unreadable message, why.</summary>
internal sealed record HandleResult(HandleOutcome Outcome, string? Reason = null);

/// <summary>
/// Handles one dispute event: records it, moves the dispute's progress on, and records the client's messages, all in
/// one transaction. Delivery from Kafka is at least once; the record of handled events makes a repeat do nothing.
/// </summary>
internal sealed class DisputeEventHandler(NotificationsDbContext db, TimeProvider clock)
{
    public static readonly string[] Channels = ["Sms", "Push"];

    public async Task<HandleResult> HandleAsync(string? messageType, byte[] value, CancellationToken cancellationToken)
    {
        if (messageType != DisputeEventTopics.V1MessageType)
        {
            return new HandleResult(HandleOutcome.Unreadable, $"Unknown message type '{messageType}'.");
        }

        DisputeEventV1? dispute;
        try
        {
            dispute = JsonSerializer.Deserialize<DisputeEventV1>(value, ContractJson.Options);
        }
        catch (JsonException exception)
        {
            return new HandleResult(HandleOutcome.Unreadable, $"Not valid JSON for {DisputeEventTopics.V1MessageType}: {exception.Message}");
        }

        if (dispute is null || dispute.EventId == Guid.Empty || dispute.DisputeId == Guid.Empty
            || string.IsNullOrWhiteSpace(dispute.Reference) || string.IsNullOrWhiteSpace(dispute.EventType) || dispute.Sequence < 1)
        {
            return new HandleResult(HandleOutcome.Unreadable, $"Missing required fields for {DisputeEventTopics.V1MessageType}.");
        }

        if (await db.ProcessedMessages.AnyAsync(m => m.MessageId == dispute.EventId, cancellationToken))
        {
            return new HandleResult(HandleOutcome.Duplicate);
        }

        var now = clock.GetUtcNow();
        var progress = await db.DisputeProgress.SingleOrDefaultAsync(p => p.DisputeId == dispute.DisputeId, cancellationToken);
        var stale = progress is not null && dispute.Sequence <= progress.LastSequence;
        var body = stale ? null : NotificationTemplates.For(dispute);
        var outcome = stale ? HandleOutcome.Stale : body is null ? HandleOutcome.NothingToSend : HandleOutcome.Notified;

        db.ProcessedMessages.Add(new ProcessedMessage
        {
            MessageId = dispute.EventId,
            DisputeId = dispute.DisputeId,
            Sequence = dispute.Sequence,
            Outcome = outcome.ToString(),
            ProcessedAt = now,
        });

        if (!stale)
        {
            if (progress is null)
            {
                db.DisputeProgress.Add(new DisputeProgress { DisputeId = dispute.DisputeId, LastSequence = dispute.Sequence, UpdatedAt = now });
            }
            else
            {
                progress.LastSequence = dispute.Sequence;
                progress.UpdatedAt = now;
            }
        }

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

        return new HandleResult(outcome);
    }
}
