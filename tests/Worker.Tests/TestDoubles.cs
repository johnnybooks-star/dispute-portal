using DisputePortal.Worker.Outbox;

namespace DisputePortal.Worker.Tests;

/// <summary>Records what the relay published, and can refuse chosen messages as a broker would.</summary>
internal sealed class RecordingPublisher : IMessagePublisher
{
    private readonly List<OutgoingMessage> _published = [];

    /// <summary>Messages the broker refuses for a reason of their own, by id.</summary>
    public HashSet<Guid> Refuse { get; } = [];

    /// <summary>When set, Kafka cannot be reached: every message fails, through no fault of its own.</summary>
    public bool Unavailable { get; set; }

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
        if (Unavailable)
        {
            throw new InvalidOperationException("All brokers are down (simulated).");
        }

        if (Refuse.Contains(message.Id))
        {
            throw new MessageRejectedException("The broker refused the message (simulated).");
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

/// <summary>Records whether the worker was asked to stop.</summary>
internal sealed class RecordingLifetime : Microsoft.Extensions.Hosting.IHostApplicationLifetime
{
    public CancellationToken ApplicationStarted => CancellationToken.None;

    public CancellationToken ApplicationStopping => CancellationToken.None;

    public CancellationToken ApplicationStopped => CancellationToken.None;

    public bool StopRequested { get; private set; }

    public void StopApplication() => StopRequested = true;
}
