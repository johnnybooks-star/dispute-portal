namespace DisputePortal.Disputes.Domain;

/// <summary>
/// How a step in a dispute reached the bank. Recorded on every timeline event, so one case can be followed across the
/// app, chat, the call centre and branches, and handoffs between them can be counted.
/// </summary>
public enum ContactChannel
{
    /// <summary>The client, in the banking app or on the website.</summary>
    Online,

    /// <summary>A consultant, in a chat conversation with the client.</summary>
    Chat,

    /// <summary>A consultant, on a call with the client.</summary>
    CallCentre,

    /// <summary>A consultant, with the client in a branch.</summary>
    Branch,

    /// <summary>Staff working the case in the agent workbench.</summary>
    Workbench,

    /// <summary>An automated process, such as the SLA sweeper or the resolution saga.</summary>
    Automated,
}

/// <summary>
/// How a request the client makes reached us: the client acting online, or a consultant capturing it for them. A client
/// who is locked out of the app, or who prefers to phone or visit a branch, is served on the same case and never has to
/// tell the story twice.
/// </summary>
public sealed record ClientContact
{
    private ClientContact(ContactChannel channel, Guid? consultantId)
    {
        Channel = channel;
        ConsultantId = consultantId;
    }

    /// <summary>The client, acting for themselves in the app or on the website.</summary>
    public static ClientContact Online { get; } = new(ContactChannel.Online, null);

    public ContactChannel Channel { get; }

    /// <summary>The consultant who captured the request, recorded as the actor on the timeline. Null when online.</summary>
    public Guid? ConsultantId { get; }

    /// <summary>A consultant captures the request for the client in a chat, on a call or in a branch.</summary>
    public static ClientContact ThroughConsultant(ContactChannel channel, Guid consultantId)
    {
        if (channel is not (ContactChannel.Chat or ContactChannel.CallCentre or ContactChannel.Branch))
        {
            throw new ArgumentOutOfRangeException(nameof(channel), channel, "Only chat, the call centre or a branch can act for a client.");
        }

        if (consultantId == Guid.Empty)
        {
            throw new ArgumentException("The consultant must be identified.", nameof(consultantId));
        }

        return new(channel, consultantId);
    }

    /// <summary>Who to record on the timeline: the consultant if there is one, otherwise the client.</summary>
    internal Actor ActorFor(Guid customerId) =>
        ConsultantId is { } consultantId ? Actor.Agent(consultantId) : Actor.Client(customerId);
}
