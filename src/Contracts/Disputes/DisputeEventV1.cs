namespace DisputePortal.Contracts.Disputes;

/// <summary>
/// Something happened to a dispute. Published to <see cref="DisputeEventTopics.V1"/> for every timeline event, keyed by
/// the dispute id, so one dispute's events are read in the order they happened.
/// </summary>
/// <remarks>
/// Messages leave the disputes service and can reach notification providers, so they carry the reference and the
/// facts a client needs to be told, never amounts, merchant names, card digits or anything a person typed. Adding an
/// optional property is compatible; renaming, removing or changing the meaning of one is a new version on a new topic.
/// Delivery is at least once: consumers ignore an <see cref="EventId"/> they have already handled.
/// </remarks>
/// <param name="EventId">Unique and stable across redeliveries. The timeline event's id.</param>
/// <param name="EventType">What happened, for example <c>DisputeSubmitted</c> or <c>ResolutionDateChanged</c>; the full list is in docs/events.</param>
/// <param name="DisputeId">The dispute, also the message key.</param>
/// <param name="Reference">The reference the client knows, for example <c>DSP-2026-000123</c>.</param>
/// <param name="CustomerId">The client, so a consumer can find how to reach them. An identifier, not contact details.</param>
/// <param name="Sequence">The event's number in the dispute's timeline: 1, 2, 3, with no gaps.</param>
/// <param name="Status">The dispute's status once the change that recorded this event was saved.</param>
/// <param name="Outcome">How the dispute ended, once it has: <c>Refunded</c>, <c>Reversed</c>, <c>Declined</c> or <c>Withdrawn</c>.</param>
/// <param name="ResolutionDueAt">The date the client was promised, once the change was saved.</param>
/// <param name="ClientTitle">The title the client sees for this event on their timeline, for example "We received your dispute".</param>
/// <param name="Channel">How the client was in touch when it happened, for example <c>Online</c> or <c>CallCentre</c>.</param>
/// <param name="OccurredAt">When it happened, in UTC.</param>
/// <param name="AnswerDueAt">
/// While the bank is waiting for the client's answer, the moment the answer is due, in UTC; otherwise null. Added
/// after the first release as an optional property, so earlier messages and consumers still work.
/// </param>
public sealed record DisputeEventV1(
    Guid EventId,
    string EventType,
    Guid DisputeId,
    string Reference,
    Guid CustomerId,
    int Sequence,
    string Status,
    string? Outcome,
    DateTimeOffset ResolutionDueAt,
    string ClientTitle,
    string Channel,
    DateTimeOffset OccurredAt,
    DateTimeOffset? AnswerDueAt = null);
