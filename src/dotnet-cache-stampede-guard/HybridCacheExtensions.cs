using Microsoft.Extensions.Caching.Hybrid;

namespace CacheStampedeGuard;

/// <summary>
/// Stampede-protected reads over <see cref="HybridCache"/>, adding soft TTL, early refresh and stale serving
/// on top of HybridCache's own coalescing.
/// </summary>
public static class HybridCacheExtensions
{
    /// <summary>
    /// Returns the cached value for <paramref name="key"/> or computes it with <paramref name="factory"/>.
    /// </summary>
    /// <param name="cache">The hybrid cache.</param>
    /// <param name="key">The cache key.</param>
    /// <param name="factory">Origin call producing the value; returning <c>null</c> means "no value" (negative).</param>
    /// <param name="policy">The policy; the guard's default when null.</param>
    /// <param name="guard">The guard; <see cref="StampedeGuard.Shared"/> when null.</param>
    /// <param name="cancellationToken">Cancels this caller's wait.</param>
    public static ValueTask<T?> GetOrComputeAsync<T>(
        this HybridCache cache,
        string key,
        Func<CancellationToken, ValueTask<T>> factory,
        StampedeGuardPolicy? policy = null,
        StampedeGuard? guard = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cache);
        return DistributedCacheExtensions.Unwrap(cache.GetOrComputeEntryAsync(key, factory, policy, guard, cancellationToken));
    }

    /// <summary>Like <see cref="GetOrComputeAsync{T}"/>, but returns freshness and source information.</summary>
    public static ValueTask<StaleEntry<T>> GetOrComputeEntryAsync<T>(
        this HybridCache cache,
        string key,
        Func<CancellationToken, ValueTask<T>> factory,
        StampedeGuardPolicy? policy = null,
        StampedeGuard? guard = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cache);
        return (guard ?? StampedeGuard.Shared).GetOrComputeEntryAsync(cache, new HybridCacheEnvelopeStore(cache), key, factory, policy, cancellationToken);
    }
}
