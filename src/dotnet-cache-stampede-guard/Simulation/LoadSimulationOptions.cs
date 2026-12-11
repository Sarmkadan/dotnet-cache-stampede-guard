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
    /// <summary>
    /// Upper bound for <see cref="Duration"/> multiplied by <see cref="RequestsPerSecond"/>; larger runs are rejected
    /// by <see cref="Validate"/> before any request list is allocated.
    /// </summary>
    public const int MaxTotalRequests = 50_000_000;

    /// <summary>
    /// Upper bound for <see cref="RequestsPerSecond"/>. The simulated clock has 100 ns resolution, so the request
    /// spacing is <c>floor(10^7 / RequestsPerSecond)</c> ticks; at this cap the spacing stays at 10 ticks or more.
    /// </summary>
    public const double MaxRequestsPerSecond = 1_000_000;

    /// <summary>Gets the simulated wall-clock duration of the run.</summary>
    public TimeSpan Duration { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Gets the request rate, in requests per second; must be finite, positive and at most
    /// <see cref="MaxRequestsPerSecond"/>. Requests are spaced by <c>floor(10^7 / RequestsPerSecond)</c> ticks
    /// (100 ns each), so the effective rate is <c>10^7 / floor(10^7 / RequestsPerSecond)</c> requests per second.
    /// </summary>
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

    /// <summary>
    /// Gets the number of requests the run issues: <c>floor(Duration x RequestsPerSecond)</c>. Only meaningful
    /// after <see cref="Validate"/> has succeeded.
    /// </summary>
    public int TotalRequests => (int)Math.Floor(Duration.TotalSeconds * RequestsPerSecond);

    /// <summary>Throws when the options are invalid.</summary>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="Duration"/> is not positive, <see cref="RequestsPerSecond"/> is not a finite positive number of at most
    /// <see cref="MaxRequestsPerSecond"/>, the number of requests exceeds <see cref="MaxTotalRequests"/>,
    /// <see cref="OriginLatency"/> is negative, or <see cref="KeyCount"/> is below 1.
    /// </exception>
    public void Validate()
    {
        if (Duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(Duration), Duration, "Duration must be positive.");
        }

        if (double.IsNaN(RequestsPerSecond) || !(RequestsPerSecond > 0) || double.IsInfinity(RequestsPerSecond))
        {
            throw new ArgumentOutOfRangeException(nameof(RequestsPerSecond), RequestsPerSecond, "RequestsPerSecond must be a positive finite number.");
        }

        if (RequestsPerSecond > MaxRequestsPerSecond)
        {
            throw new ArgumentOutOfRangeException(nameof(RequestsPerSecond), RequestsPerSecond, "RequestsPerSecond must not exceed 1000000; the simulated clock has 100 ns resolution.");
        }

        var total = Duration.TotalSeconds * RequestsPerSecond;
        if (total > MaxTotalRequests)
        {
            throw new ArgumentOutOfRangeException(
                nameof(Duration),
                Duration,
                FormattableString.Invariant($"Duration x RequestsPerSecond is {total:N0} requests; the simulator supports at most {MaxTotalRequests:N0}. Shorten Duration or lower RequestsPerSecond."));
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
