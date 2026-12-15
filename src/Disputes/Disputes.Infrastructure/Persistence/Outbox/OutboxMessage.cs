using System.Diagnostics;
using System.Text.Json;
using DisputePortal.Contracts;
using DisputePortal.Contracts.Disputes;
using DisputePortal.Disputes.Domain;

namespace DisputePortal.Disputes.Infrastructure.Persistence.Outbox;

/// <summary>
/// An integration event waiting to be published, written in the same transaction as the change it describes
/// (ADR-0005). The application only ever adds these; delivery is recorded by the relay in columns the application
/// cannot see or change (see <see cref="Sql.OutboxSql"/>).
/// </summary>
internal sealed class OutboxMessage
{
    private OutboxMessage()
    {
    }

    /// <summary>The message id: the timeline event's id, so a consumer can recognise a redelivery.</summary>
    public Guid Id { get; private set; }

    public string Topic { get; private set; } = string.Empty;

    /// <summary>The Kafka message key. The dispute id, so one dispute's events stay in order on one partition.</summary>
    public string MessageKey { get; private set; } = string.Empty;

    /// <summary>
    /// The message's place among those with the same key: the timeline sequence. The relay sends each key's messages
    /// in this order, whatever order the rows were inserted in.
    /// </summary>
    public int KeySequence { get; private set; }

    public string MessageType { get; private set; } = string.Empty;

    /// <summary>
    /// The message body as JSON, written once here. Stored as <c>json</c>, which keeps the text exactly as written, so
    /// every delivery sends the contract's own bytes (<c>jsonb</c> would reorder and reformat them).
    /// </summary>
    public string Payload { get; private set; } = string.Empty;

    /// <summary>The W3C trace context of the change, so the trace continues through Kafka. Null outside a trace.</summary>
    public string? TraceParent { get; private set; }

    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>
    /// The message for a timeline event, describing the dispute as the change being saved leaves it. Only the fields of
    /// <see cref="DisputeEventV1"/> are copied: never the description, amounts, merchant, card digits or event data,
    /// which can hold free text. Times are converted to UTC: the domain works in South African time, but other systems
    /// read these messages.
    /// </summary>
    public static OutboxMessage For(Dispute dispute, DisputeEvent disputeEvent)
    {
        ArgumentNullException.ThrowIfNull(dispute);
        ArgumentNullException.ThrowIfNull(disputeEvent);

        var message = new DisputeEventV1(
            EventId: disputeEvent.Id,
            EventType: disputeEvent.Type,
            DisputeId: dispute.Id,
            Reference: dispute.Reference,
            CustomerId: dispute.CustomerId,
            Sequence: disputeEvent.Sequence,
            Status: dispute.Status.ToString(),
            Outcome: dispute.Outcome?.ToString(),
            ResolutionDueAt: dispute.SlaDueAt.ToUniversalTime(),
            ClientTitle: ClientWording.EventTitle(disputeEvent.Type),
            Channel: disputeEvent.Channel.ToString(),
            OccurredAt: disputeEvent.OccurredAt.ToUniversalTime(),
            AnswerDueAt: dispute.ClientInfoDueAt?.ToUniversalTime());

        return new OutboxMessage
        {
            Id = disputeEvent.Id,
            Topic = DisputeEventTopics.V1,
            MessageKey = dispute.Id.ToString(),
            KeySequence = disputeEvent.Sequence,
            MessageType = DisputeEventTopics.V1MessageType,
            Payload = JsonSerializer.Serialize(message, ContractJson.Options),
            TraceParent = Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.Id : null,
            OccurredAt = disputeEvent.OccurredAt,
        };
    }
}
