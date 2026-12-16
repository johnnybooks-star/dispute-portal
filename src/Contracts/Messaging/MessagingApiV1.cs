namespace DisputePortal.Contracts.Messaging;

/// <summary>
/// The messaging provider's API, version 1: how the notifications service hands an SMS or a push message to the bank's
/// messaging gateway. The bank simulator serves the same contract, so the client and the simulator can't drift.
/// </summary>
/// <remarks>
/// The recipient is the client's id, never a phone number or a device token: the messaging gateway looks up where to
/// deliver, so the portal never holds contact details.
/// </remarks>
public static class MessagingApiV1
{
    /// <summary>Accepts one message. Answers 202 with <see cref="SendMessageResponse"/>.</summary>
    public const string SendPath = "/v1/messages";

    /// <summary>
    /// Required on every send. A repeat with the same key and the same message gets the first answer again and sends
    /// nothing new, so a retry after a lost response can never reach the client twice. The same key with a different
    /// message is refused (422).
    /// </summary>
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    /// <summary>The channels the provider delivers on.</summary>
    public static readonly IReadOnlySet<string> Channels = new HashSet<string>(["Sms", "Push"], StringComparer.Ordinal);

    /// <summary>One SMS segment, the most a message may hold.</summary>
    public const int MaxBodyLength = 160;
}

/// <summary>A message to send.</summary>
/// <param name="Channel"><c>Sms</c> or <c>Push</c>.</param>
/// <param name="Recipient">The client's id.</param>
/// <param name="Body">The text, at most one SMS segment.</param>
public sealed record SendMessageRequest(string Channel, Guid Recipient, string Body);

/// <summary>The provider's id for an accepted message, for tracing a complaint back to a delivery.</summary>
public sealed record SendMessageResponse(string MessageId);
