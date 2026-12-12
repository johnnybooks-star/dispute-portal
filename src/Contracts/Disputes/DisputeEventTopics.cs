namespace DisputePortal.Contracts.Disputes;

/// <summary>Where dispute events are published, and the headers each message carries.</summary>
public static class DisputeEventTopics
{
    /// <summary>The topic for <see cref="DisputeEventV1"/>. A breaking change gets a new version and a new topic.</summary>
    public const string V1 = "disputes.dispute-events.v1";

    /// <summary>The <see cref="Type"/> header's value for <see cref="DisputeEventV1"/>.</summary>
    public const string V1MessageType = "dispute-event.v1";

    /// <summary>Header naming the message's type and version, so a consumer can refuse one it does not understand.</summary>
    public const string Type = "message-type";

    /// <summary>Header with the message's id, the same as <see cref="DisputeEventV1.EventId"/>, for deduplication.</summary>
    public const string MessageId = "message-id";

    /// <summary>W3C trace context header, so a trace continues from the change that produced the event.</summary>
    public const string TraceParent = "traceparent";
}
