using System.ComponentModel.DataAnnotations;

namespace DisputePortal.Worker.Outbox;

/// <summary>How the outbox relay works. Bound from the <c>Outbox</c> section; checked when the worker starts.</summary>
internal sealed class OutboxRelayOptions
{
    public const string Section = "Outbox";

    /// <summary>The most messages read and published in one round. They belong to different disputes.</summary>
    [Range(1, 1000)]
    public int BatchSize { get; set; } = 100;

    /// <summary>How long to wait before looking again when there was nothing to send.</summary>
    [Range(typeof(TimeSpan), "00:00:00.050", "00:01:00")]
    public TimeSpan IdleDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>How long a standby waits before trying again to become the active relay.</summary>
    [Range(typeof(TimeSpan), "00:00:00.050", "00:05:00")]
    public TimeSpan StandbyDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The wait after the first failed attempt; it doubles with each failure, up to <see cref="MaxRetryDelay"/>.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:10:00")]
    public TimeSpan FirstRetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    [Range(typeof(TimeSpan), "00:00:00", "01:00:00")]
    public TimeSpan MaxRetryDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// After Kafka has refused a message this many times for a reason of its own, it is set aside for an operator, so
    /// one bad message cannot hold up the rest of its dispute forever. Kafka being unavailable never counts.
    /// </summary>
    [Range(1, 1000)]
    public int MaxAttempts { get; set; } = 12;

    /// <summary>
    /// How long a sent message is kept, for investigations, before the relay removes it. At least a day: the database
    /// function that removes them refuses anything shorter.
    /// </summary>
    [Range(typeof(TimeSpan), "1.00:00:00", "90.00:00:00")]
    public TimeSpan Retention { get; set; } = TimeSpan.FromDays(7);

    /// <summary>How often the relay removes sent messages older than <see cref="Retention"/>.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "1.00:00:00")]
    public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromHours(1);

    /// <summary>The wait before trying again after the database could not be reached.</summary>
    [Range(typeof(TimeSpan), "00:00:00.050", "00:05:00")]
    public TimeSpan ErrorDelay { get; set; } = TimeSpan.FromSeconds(5);
}
