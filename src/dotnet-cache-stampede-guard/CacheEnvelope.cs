namespace CacheStampedeGuard;

/// <summary>
/// A cached value together with the metadata needed for early refresh and stale serving.
/// </summary>
/// <typeparam name="T">The cached value type.</typeparam>
/// <param name="Value">The cached value; <c>default</c> for negative entries.</param>
/// <param name="ComputedAt">When the value was produced by the origin.</param>
/// <param name="ComputeDuration">How long the origin took to produce the value.</param>
/// <param name="SoftTtl">Lifetime after which the value is considered stale.</param>
/// <param name="HardTtl">Lifetime after which the value must not be served at all.</param>
/// <param name="IsNegative">Whether this entry records the absence of a value.</param>
public sealed record CacheEnvelope<T>(
    T? Value,
    DateTimeOffset ComputedAt,
    TimeSpan ComputeDuration,
    TimeSpan SoftTtl,
    TimeSpan HardTtl,
    bool IsNegative = false)
{
    /// <summary>Gets the instant at which the entry becomes stale; saturates at <see cref="DateTimeOffset.MaxValue"/>.</summary>
    public DateTimeOffset SoftExpiresAt => SaturatingAdd(ComputedAt, SoftTtl);

    /// <summary>Gets the instant at which the entry must no longer be served; saturates at <see cref="DateTimeOffset.MaxValue"/>.</summary>
    public DateTimeOffset HardExpiresAt => SaturatingAdd(ComputedAt, HardTtl);

    /// <summary>Returns <c>true</c> when <paramref name="now"/> is before the soft expiry.</summary>
    public bool IsFresh(DateTimeOffset now) => now < SoftExpiresAt;

    /// <summary>Returns <c>true</c> when <paramref name="now"/> is before the hard expiry.</summary>
    public bool IsUsable(DateTimeOffset now) => now < HardExpiresAt;

    private static DateTimeOffset SaturatingAdd(DateTimeOffset instant, TimeSpan ttl)
    {
        if (ttl.Ticks > DateTimeOffset.MaxValue.UtcTicks - instant.UtcTicks)
        {
            return DateTimeOffset.MaxValue;
        }

        if (ttl.Ticks < DateTimeOffset.MinValue.UtcTicks - instant.UtcTicks)
        {
            return DateTimeOffset.MinValue;
        }

        return instant + ttl;
    }
}
