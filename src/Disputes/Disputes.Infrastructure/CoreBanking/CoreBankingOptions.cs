using System.ComponentModel.DataAnnotations;

namespace DisputePortal.Disputes.Infrastructure.CoreBanking;

/// <summary>
/// Where core banking is and how long the portal waits for it. Without an address the API uses the in-process
/// simulation (the single-container demo and tests).
/// </summary>
/// <remarks>
/// The defaults keep the slowest answer a client can get, when core banking is down, at about three seconds: one
/// attempt is given a second, a failed or slow attempt is retried twice with a short, jittered pause, and everything
/// together stops at three seconds. When half of at least ten calls in 30 seconds fail, the circuit opens and calls
/// fail at once for 15 seconds, so a struggling core banking system is not flooded with retries.
/// </remarks>
public sealed record CoreBankingOptions
{
    public const string Section = "CoreBanking";

    /// <summary>The gRPC address, for example https://core-banking.bank.example or http://bank-simulator:8080 locally.</summary>
    public Uri? Address { get; set; }

    [Range(typeof(TimeSpan), "00:00:00.050", "00:00:30")]
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(1);

    [Range(typeof(TimeSpan), "00:00:00.100", "00:01:00")]
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(3);

    /// <summary>Retries after the first attempt. Safe because every call is a read.</summary>
    [Range(0, 5)]
    public int Retries { get; set; } = 2;

    /// <summary>The first pause before a retry; later ones grow, with jitter so callers don't retry in step.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:00:05")]
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromMilliseconds(100);

    [Range(0.01, 1.0)]
    public double FailureRatio { get; set; } = 0.5;

    [Range(2, 10_000)]
    public int MinimumThroughput { get; set; } = 10;

    [Range(typeof(TimeSpan), "00:00:00.500", "00:10:00")]
    public TimeSpan SamplingDuration { get; set; } = TimeSpan.FromSeconds(30);

    [Range(typeof(TimeSpan), "00:00:00.500", "00:10:00")]
    public TimeSpan BreakDuration { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>How long a client's profile (their first name) is kept in the cache. Zero turns the cache off.</summary>
    [Range(typeof(TimeSpan), "00:00:00", "01:00:00")]
    public TimeSpan CacheProfileFor { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// How long a client's transaction list is kept. Short, because a pending payment can post at any moment; the
    /// transaction a dispute is lodged on is always read fresh. Zero turns the cache off.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:00", "00:10:00")]
    public TimeSpan CacheTransactionsFor { get; set; } = TimeSpan.FromSeconds(60);
}
