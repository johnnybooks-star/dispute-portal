using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace DisputePortal.Worker.Outbox;

/// <summary>
/// Traces and metrics for the relay. The lag (age of the oldest message waiting) is the number to alert on: it grows
/// when Kafka is down, when the relay is stopped, or when one message keeps failing.
/// </summary>
internal sealed class OutboxTelemetry : IDisposable
{
    public const string Name = "DisputePortal.Worker.Outbox";

    private readonly Meter _meter;
    private long _pending;
    private double _lagSeconds;
    private long _failed;

    public OutboxTelemetry(IMeterFactory meters)
    {
        ArgumentNullException.ThrowIfNull(meters);
        _meter = meters.Create(Name);
        Published = _meter.CreateCounter<long>("outbox.published", "{message}", "Messages Kafka confirmed.");
        FailedAttempts = _meter.CreateCounter<long>("outbox.failed_attempts", "{attempt}", "Publish attempts that failed.");
        SetAside = _meter.CreateCounter<long>("outbox.set_aside", "{message}", "Messages set aside after the last attempt.");
        _meter.CreateObservableGauge("outbox.pending", () => Volatile.Read(ref _pending), "{message}", "Messages waiting to be sent.");
        _meter.CreateObservableGauge("outbox.lag", () => Volatile.Read(ref _lagSeconds), "s", "Age of the oldest message waiting.");
        _meter.CreateObservableGauge("outbox.failed", () => Volatile.Read(ref _failed), "{message}", "Messages set aside, waiting for an operator.");
    }

    /// <summary>One span per message published, continuing the trace of the change that produced it.</summary>
    public static ActivitySource Source { get; } = new(Name);

    public Counter<long> Published { get; }

    public Counter<long> FailedAttempts { get; }

    public Counter<long> SetAside { get; }

    public void Record(OutboxBacklog backlog)
    {
        Volatile.Write(ref _pending, backlog.Pending);
        Volatile.Write(ref _lagSeconds, backlog.OldestPendingAge.TotalSeconds);
        Volatile.Write(ref _failed, backlog.Failed);
    }

    public void Dispose() => _meter.Dispose();
}
