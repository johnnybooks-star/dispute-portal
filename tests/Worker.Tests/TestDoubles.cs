using DisputePortal.Worker.Outbox;

namespace DisputePortal.Worker.Tests;

/// <summary>Records what the relay published, and can refuse chosen messages as a broker would.</summary>
internal sealed class RecordingPublisher : IMessagePublisher
{
    private readonly List<OutgoingMessage> _published = [];

    /// <summary>Messages to refuse, by id.</summary>
    public HashSet<Guid> Refuse { get; } = [];

    public IReadOnlyList<OutgoingMessage> Published
    {
        get
        {
            lock (_published)
            {
                return [.. _published];
            }
        }
    }

    public Task PublishAsync(OutgoingMessage message, CancellationToken cancellationToken)
    {
        if (Refuse.Contains(message.Id))
        {
            throw new InvalidOperationException("The broker refused the message (simulated).");
        }

        lock (_published)
        {
            _published.Add(message);
        }

        return Task.CompletedTask;
    }
}

/// <summary>A clock the test moves by hand, so retry delays can pass without waiting.</summary>
internal sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}
