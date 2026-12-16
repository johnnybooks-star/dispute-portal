using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace DisputePortal.Notifications;

/// <summary>
/// Traces and metrics for the consumer and the sender. Each event's span continues the trace of the change that
/// produced it.
/// </summary>
internal sealed class NotificationsTelemetry : IDisposable
{
    public const string Name = "DisputePortal.Notifications";

    private readonly Meter _meter;

    private readonly TimeProvider _clock;

    public NotificationsTelemetry(IMeterFactory meters, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(meters);
        _clock = clock;
        _meter = meters.Create(Name);
        Handled = _meter.CreateCounter<long>("notifications.handled", "{event}", "Events handled, by outcome.");
        DeadLettered = _meter.CreateCounter<long>("notifications.dead_lettered", "{event}", "Unreadable events kept on the dead-letter topic.");
        Retries = _meter.CreateCounter<long>("notifications.retries", "{attempt}", "Attempts that failed and will be tried again.");
        Delivered = _meter.CreateCounter<long>(
            "notifications.delivered", "{message}", "Messages leaving the outbox, by outcome (Sent, Retry, NotTried, Failed, Expired, Superseded) and channel.");

        // How long the oldest unsent message has waited: zero when the outbox is empty. The objective for telling the
        // client is measured on it, and a provider outage shows here first.
        _meter.CreateObservableGauge(
            "notifications.oldest_pending_age",
            () => OldestPendingSince is { } since ? Math.Max(0, (_clock.GetUtcNow() - since).TotalSeconds) : 0,
            "s",
            "Age of the oldest message waiting to be sent.");
    }

    public static ActivitySource Source { get; } = new(Name);

    public Counter<long> Handled { get; }

    public Counter<long> DeadLettered { get; }

    public Counter<long> Retries { get; }

    public Counter<long> Delivered { get; }

    /// <summary>When the oldest unsent message was written, as of the sender's last pass; null when none is waiting.</summary>
    public DateTimeOffset? OldestPendingSince { get; set; }

    public void Dispose() => _meter.Dispose();
}
