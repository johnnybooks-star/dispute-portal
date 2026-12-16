using System.ComponentModel.DataAnnotations;

namespace DisputePortal.BankSimulator;

/// <summary>
/// Faults the simulator can inject, to prove the portal's resilience against a slow or failing core banking system.
/// Off by default. Set under "Chaos", for example Chaos__FailureRate=0.5 in compose.
/// </summary>
public sealed class ChaosOptions
{
    public const string Section = "Chaos";

    /// <summary>Added to every call before it answers.</summary>
    [Range(0, 60_000)]
    public int LatencyMilliseconds { get; set; }

    /// <summary>The share of calls answered with UNAVAILABLE, from 0 (none) to 1 (all).</summary>
    [Range(0.0, 1.0)]
    public double FailureRate { get; set; }

    /// <summary>The first this many calls after start answer UNAVAILABLE, then calls succeed: a short outage on demand.</summary>
    [Range(0, 1_000_000)]
    public int FailFirstCalls { get; set; }
}

/// <summary>Counts calls, so a short outage can end after a set number of them, and tests can see what arrived.</summary>
public sealed class ChaosState
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    /// <summary>Records a call and returns how many there have been, this one included.</summary>
    public int Next() => Interlocked.Increment(ref _calls);
}
