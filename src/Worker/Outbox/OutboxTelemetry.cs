using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace DisputePortal.Worker.Outbox;

/// <summary>
/// Traces and metrics for the relay. Every instance reports the backlog, standbys included, so the lag (age of the oldest
/// message waiting, by the database's clock) keeps growing and alerting when Kafka is down, when no relay is active, or
/// when one message keeps being refused. <c>outbox.active</c> is 1 on the active relay and 0 elsewhere: summed across
/// instances it must be 1.
/// </summary>
internal sealed class OutboxTelemetry : IDisposable
{
    public const string Name = "DisputePortal.Worker.Outbox";

    private readonly Meter _meter;
    private long _pending;
    private double _lagSeconds;
    private long _failed;
    private int _active;

    public OutboxTelemetry(IMeterFactory meters)
    {
        ArgumentNullException.ThrowIfNull(meters);
        _meter = meters.Create(Name);
        Published = _meter.CreateCounter<long>("outbox.published", "{message}", "Messages Kafka confirmed.");
        Rejected = _meter.CreateCounter<long>("outbox.rejected", "{attempt}", "Attempts Kafka refused for a reason of the message's own.");
        UnavailableRounds = _meter.CreateCounter<long>("outbox.kafka_unavailable", "{round}", "Rounds paused because Kafka was unavailable.");
        SetAside = _meter.CreateCounter<long>("outbox.set_aside", "{message}", "Messages set aside after the last attempt.");
        _meter.CreateObservableGauge("outbox.pending", () => Volatile.Read(ref _pending), "{message}", "Messages waiting to be sent.");
        _meter.CreateObservableGauge("outbox.lag", () => Volatile.Read(ref _lagSeconds), "s", "Age of the oldest message waiting.");
        _meter.CreateObservableGauge("outbox.failed", () => Volatile.Read(ref _failed), "{message}", "Messages set aside, waiting for an operator.");
        _meter.CreateObservableGauge("outbox.active", () => Volatile.Read(ref _active), "{relay}", "1 on the active relay, 0 on a standby.");
    }

    /// <summary>One span per message published, continuing the trace of the change that produced it.</summary>
    public static ActivitySource Source { get; } = new(Name);

    public Counter<long> Published { get; }

    public Counter<long> Rejected { get; }

    public Counter<long> UnavailableRounds { get; }

    public Counter<long> SetAside { get; }

    public void Record(OutboxBacklog backlog)
    {
        Volatile.Write(ref _pending, backlog.Pending);
        Volatile.Write(ref _lagSeconds, backlog.OldestPendingAge.TotalSeconds);
        Volatile.Write(ref _failed, backlog.Failed);
    }

    public void SetActive(bool active) => Volatile.Write(ref _active, active ? 1 : 0);

    public void Dispose() => _meter.Dispose();
}
