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
/// A message for the client on one channel, and this service's outbox for it: written with the event that caused it,
/// then sent to the messaging provider by <c>NotificationSender</c>. It holds the client's id, never their phone number
/// or address. Once written, who it is for and what it says never change; only its delivery columns move.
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

    /// <summary>Where delivery stands; one of <see cref="NotificationStatus"/>.</summary>
    public string Status { get; init; } = NotificationStatus.Pending;

    /// <summary>Attempts that reached the provider, or tried to, and failed.</summary>
    public int Attempts { get; init; }

    /// <summary>When the sender may next pick it up: at once for a new message, later after a failure or while leased.</summary>
    public DateTimeOffset NextAttemptAt { get; init; }

    public DateTimeOffset? SentAt { get; init; }

    /// <summary>The provider's id for the message once accepted.</summary>
    public string? ProviderMessageId { get; init; }

    /// <summary>What went wrong last, as a short code such as <c>HTTP 503</c> or <c>Timeout</c>; never a message body.</summary>
    public string? LastError { get; init; }
}

/// <summary>Where a notification's delivery stands.</summary>
internal static class NotificationStatus
{
    /// <summary>Waiting to be sent, for the first time or again after a failure.</summary>
    public const string Pending = "Pending";

    /// <summary>Accepted by the provider.</summary>
    public const string Sent = "Sent";

    /// <summary>Refused by the provider as invalid; another attempt would be refused too.</summary>
    public const string Failed = "Failed";

    /// <summary>Not sent in time: news a day old is not worth a client's attention, and may no longer be true.</summary>
    public const string Expired = "Expired";

    /// <summary>Not sent, because a newer message about the same dispute on the same channel replaced it.</summary>
    public const string Superseded = "Superseded";
}
