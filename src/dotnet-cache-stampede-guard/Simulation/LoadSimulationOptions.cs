namespace CacheStampedeGuard.Simulation;

/// <summary>
/// How the simulated client talks to the cache.
/// </summary>
public enum SimulationMode
{
    /// <summary>Requests go through <see cref="StampedeGuard"/> with the configured policy.</summary>
    Guarded,

    /// <summary>Classic cache-aside without coalescing: every miss calls the origin. Baseline for comparisons.</summary>
    NaiveCacheAside,
}

/// <summary>
/// Parameters of a deterministic load simulation.
/// </summary>
public sealed record LoadSimulationOptions
{
    /// <summary>Gets the simulated wall-clock duration of the run.</summary>
    public TimeSpan Duration { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>Gets the request rate, evenly spaced.</summary>
    public double RequestsPerSecond { get; init; } = 100;

    /// <summary>Gets the origin latency per call.</summary>
    public TimeSpan OriginLatency { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>Gets the number of distinct keys; requests pick one at random.</summary>
    public int KeyCount { get; init; } = 1;

    /// <summary>Gets the random seed; same seed and options give the same report.</summary>
    public int Seed { get; init; } = 42;

    /// <summary>Gets the caching policy (its <see cref="StampedeGuardPolicy.SoftTtl"/> is the TTL in naive mode).</summary>
    public StampedeGuardPolicy Policy { get; init; } = StampedeGuardPolicy.Default;

    /// <summary>Gets the client mode.</summary>
    public SimulationMode Mode { get; init; } = SimulationMode.Guarded;

    /// <summary>
    /// Gets an optional predicate on elapsed simulated time; when it returns <c>true</c> the origin call fails.
    /// </summary>
    public Func<TimeSpan, bool>? OriginFailsAt { get; init; }

    /// <summary>Throws when the options are invalid.</summary>
    public void Validate()
    {
        if (Duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(Duration), Duration, "Duration must be positive.");
        }

        if (!(RequestsPerSecond > 0) || double.IsInfinity(RequestsPerSecond))
        {
            throw new ArgumentOutOfRangeException(nameof(RequestsPerSecond), RequestsPerSecond, "RequestsPerSecond must be a positive finite number.");
        }

        if (OriginLatency < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(OriginLatency), OriginLatency, "OriginLatency must not be negative.");
        }

        if (KeyCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(KeyCount), KeyCount, "KeyCount must be at least 1.");
        }

        ArgumentNullException.ThrowIfNull(Policy);
        Policy.Validate();
    }
}
