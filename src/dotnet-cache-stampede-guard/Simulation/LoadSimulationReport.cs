namespace CacheStampedeGuard.Simulation;

/// <summary>
/// Outcome of a load simulation.
/// </summary>
public sealed record LoadSimulationReport
{
    /// <summary>Gets the total number of client requests.</summary>
    public int TotalRequests { get; init; }

    /// <summary>Gets the number of origin calls (the number this library exists to minimise).</summary>
    public int OriginCalls { get; init; }

    /// <summary>Gets the highest number of concurrent origin calls observed.</summary>
    public int MaxConcurrentOriginCalls { get; init; }

    /// <summary>Gets the number of requests answered from a fresh cache entry.</summary>
    public int CacheHits { get; init; }

    /// <summary>Gets the number of requests that waited on another caller's origin call.</summary>
    public int CoalescedWaits { get; init; }

    /// <summary>Gets the number of requests answered with a stale value.</summary>
    public int StaleServes { get; init; }

    /// <summary>Gets the number of early refreshes started by XFetch.</summary>
    public int EarlyRefreshes { get; init; }

    /// <summary>Gets the number of requests that failed with an origin error.</summary>
    public int FailedRequests { get; init; }

    /// <summary>Gets the share of requests that did not wait for the origin.</summary>
    public double HitRatio => TotalRequests == 0 ? 0 : (double)(CacheHits + StaleServes) / TotalRequests;
}
