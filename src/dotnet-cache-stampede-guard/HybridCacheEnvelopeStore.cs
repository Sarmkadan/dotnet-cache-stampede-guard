using Microsoft.Extensions.Caching.Hybrid;

namespace CacheStampedeGuard;

/// <summary>
/// <see cref="IEnvelopeStore"/> over a <see cref="HybridCache"/>. Reads probe the cache without
/// populating it; writes set both local and distributed tiers to the hard TTL.
/// </summary>
public sealed class HybridCacheEnvelopeStore : IEnvelopeStore, IEnvelopeStoreScope
{
    private static readonly HybridCacheEntryOptions ProbeOptions = new()
    {
        Flags = HybridCacheEntryFlags.DisableLocalCacheWrite | HybridCacheEntryFlags.DisableDistributedCacheWrite,
    };

    private readonly HybridCache _cache;

    /// <summary>Wraps <paramref name="cache"/>.</summary>
    public HybridCacheEnvelopeStore(HybridCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        _cache = cache;
    }

    /// <inheritdoc />
    public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken)
        => _cache.GetOrCreateAsync<byte[]?>(
            key,
            static _ => ValueTask.FromResult<byte[]?>(null),
            ProbeOptions,
            tags: null,
            cancellationToken);

    /// <inheritdoc />
    public ValueTask SetAsync(string key, byte[] payload, TimeSpan timeToLive, CancellationToken cancellationToken)
        => _cache.SetAsync(
            key,
            payload,
            new HybridCacheEntryOptions { Expiration = StoreTtl.Clamp(timeToLive), LocalCacheExpiration = StoreTtl.Clamp(timeToLive) },
            tags: null,
            cancellationToken);

    object IEnvelopeStoreScope.Scope => _cache;
}
