namespace DisputePortal.Worker.Outbox;

/// <summary>
/// The broker refused this message itself, for example because it is larger than the topic allows. Sending it again
/// unchanged will fail again, so these attempts count towards setting the message aside.
/// </summary>
/// <remarks>
/// Any other failure means Kafka could not be reached or is misconfigured. That is not the message's fault: the relay
/// pauses and leaves every message as it is, so an outage of any length sets nothing aside and changes no order.
/// </remarks>
internal sealed class MessageRejectedException : Exception
{
    public MessageRejectedException()
    {
    }

    public MessageRejectedException(string message)
        : base(message)
    {
    }

    public MessageRejectedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
