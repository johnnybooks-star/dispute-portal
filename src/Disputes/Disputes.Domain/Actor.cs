namespace DisputePortal.Disputes.Domain;

public enum ActorType
{
    Client,
    Agent,
    Supervisor,

    /// <summary>Automated processes, such as the SLA sweeper or the resolution saga.</summary>
    System,
}

/// <summary>Who performed an action. Recorded on every timeline event and audit record.</summary>
/// <param name="Type">The kind of actor.</param>
/// <param name="Id">The user's identifier, or the process name for <see cref="ActorType.System"/>.</param>
public sealed record Actor(ActorType Type, string Id)
{
    public static Actor Client(Guid customerId) => new(ActorType.Client, customerId.ToString());

    public static Actor Agent(Guid agentId) => new(ActorType.Agent, agentId.ToString());

    public static Actor Supervisor(Guid supervisorId) => new(ActorType.Supervisor, supervisorId.ToString());

    public static Actor System(string processName) => new(ActorType.System, processName);
}
