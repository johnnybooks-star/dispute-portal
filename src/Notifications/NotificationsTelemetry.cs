using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace DisputePortal.Notifications;

/// <summary>Traces and metrics for the consumer. Each event's span continues the trace of the change that produced it.</summary>
internal sealed class NotificationsTelemetry : IDisposable
{
    public const string Name = "DisputePortal.Notifications";

    private readonly Meter _meter;

    public NotificationsTelemetry(IMeterFactory meters)
    {
        ArgumentNullException.ThrowIfNull(meters);
        _meter = meters.Create(Name);
        Handled = _meter.CreateCounter<long>("notifications.handled", "{event}", "Events handled, by outcome.");
        DeadLettered = _meter.CreateCounter<long>("notifications.dead_lettered", "{event}", "Unreadable events kept on the dead-letter topic.");
        Retries = _meter.CreateCounter<long>("notifications.retries", "{attempt}", "Attempts that failed and will be tried again.");
    }

    public static ActivitySource Source { get; } = new(Name);

    public Counter<long> Handled { get; }

    public Counter<long> DeadLettered { get; }

    public Counter<long> Retries { get; }

    public void Dispose() => _meter.Dispose();
}
