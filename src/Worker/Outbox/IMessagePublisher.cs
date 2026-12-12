namespace DisputePortal.Worker.Outbox;

/// <summary>A message on its way to the broker, with the headers every message carries.</summary>
/// <param name="Id">The message id, sent as the <c>message-id</c> header so consumers can ignore a redelivery.</param>
/// <param name="TraceParent">W3C trace context, so the consumer's work joins the trace of the change.</param>
internal sealed record OutgoingMessage(Guid Id, string Topic, string Key, string MessageType, byte[] Payload, string? TraceParent);

/// <summary>Sends a message and completes only once the broker has confirmed it. Throws when it was not stored.</summary>
internal interface IMessagePublisher
{
    Task PublishAsync(OutgoingMessage message, CancellationToken cancellationToken);
}
