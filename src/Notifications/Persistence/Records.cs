namespace DisputePortal.Notifications.Persistence;

/// <summary>
/// A dispute event this service has handled, whatever it did with it. Its id is the event id, so a redelivered event
/// is recognised and does nothing (the inbox pattern).
/// </summary>
internal sealed class ProcessedMessage
{
    public Guid MessageId { get; init; }

    public Guid DisputeId { get; init; }

    public int Sequence { get; init; }

    /// <summary>What was done: <c>Notified</c>, <c>NothingToSend</c> or <c>Stale</c>.</summary>
    public string Outcome { get; init; } = string.Empty;

    public DateTimeOffset ProcessedAt { get; init; }
}

/// <summary>
/// Where a dispute stands, as far as this service has seen, and what the client was last told. Events can arrive late,
/// for example one the relay set aside and sent again after an operator fixed it. A late message is sent only if it is
/// still true: the dispute is still in the status that message describes, and the client has not been told anything
/// newer.
/// </summary>
internal sealed class DisputeProgress
{
    public Guid DisputeId { get; init; }

    /// <summary>The highest sequence seen for the dispute, silent events included.</summary>
    public int LastSequence { get; set; }

    /// <summary>The dispute's status as of <see cref="LastSequence"/>.</summary>
    public string LatestStatus { get; set; } = string.Empty;

    /// <summary>The sequence of the last event the client was sent a message for; 0 before the first.</summary>
    public int LastNotifiedSequence { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// A message for the client on one channel, as handed to the provider. Today the provider is simulated: this record
/// is what would have been sent. It holds the client's id, never their phone number or address.
/// </summary>
internal sealed class Notification
{
    public Guid Id { get; init; }

    /// <summary>The event that caused it.</summary>
    public Guid MessageId { get; init; }

    public Guid CustomerId { get; init; }

    public string Reference { get; init; } = string.Empty;

    public string EventType { get; init; } = string.Empty;

    /// <summary><c>Sms</c> or <c>Push</c>.</summary>
    public string Channel { get; init; } = string.Empty;

    public string Body { get; init; } = string.Empty;

    public DateTimeOffset CreatedAt { get; init; }
}
