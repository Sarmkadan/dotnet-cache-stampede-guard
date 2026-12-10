namespace CacheStampedeGuard;

/// <summary>
/// Per-call caching policy: TTLs, early refresh, stale serving, jitter and negative caching.
/// </summary>
public sealed record StampedeGuardPolicy
{
    /// <summary>Gets the time after which a value is stale. Default 5 minutes.</summary>
    public TimeSpan SoftTtl { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Gets the time after which a value must not be served. Default 15 minutes.</summary>
    public TimeSpan HardTtl { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>Gets the probabilistic early refresh policy, or <c>null</c> to disable it.</summary>
    public XFetchPolicy? EarlyRefresh { get; init; } = XFetchPolicy.Default;

    /// <summary>
    /// Gets a value indicating whether stale values are returned immediately while a background refresh runs.
    /// </summary>
    public bool StaleWhileRevalidate { get; init; } = true;

    /// <summary>Gets a value indicating whether a stale value is returned when the origin throws.</summary>
    public bool ServeStaleOnError { get; init; } = true;

    /// <summary>
    /// Gets the maximum relative jitter added to both TTLs (0.1 means up to +10%), so keys written together do not expire together.
    /// </summary>
    public double JitterRatio { get; init; } = 0.1;

    /// <summary>Gets the TTL for negative results, or <c>null</c> to not cache them at all.</summary>
    public TimeSpan? NegativeTtl { get; init; }

    /// <summary>
    /// Gets a predicate that classifies a non-null origin result as a negative (absent) value, e.g. an empty list or a sentinel.
    /// Receives the boxed result. Left <c>null</c>, only <c>null</c> results are negative.
    /// Applied only when the origin runs; cached entries keep the classification they were written with.
    /// </summary>
    public Func<object?, bool>? IsNegative { get; init; }

    /// <summary>A shared instance with default settings.</summary>
    public static StampedeGuardPolicy Default { get; } = new();

    /// <summary>Throws when the policy is inconsistent.</summary>
    public void Validate()
    {
        if (SoftTtl <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(SoftTtl), SoftTtl, "SoftTtl must be positive.");
        }

        if (HardTtl < SoftTtl)
        {
            throw new ArgumentOutOfRangeException(nameof(HardTtl), HardTtl, "HardTtl must be greater than or equal to SoftTtl.");
        }

        if (double.IsNaN(JitterRatio) || JitterRatio < 0 || JitterRatio > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(JitterRatio), JitterRatio, "JitterRatio must be between 0 and 1.");
        }

        if (NegativeTtl is { } negative && negative <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(NegativeTtl), negative, "NegativeTtl must be positive when set.");
        }
    }
}
