using Microsoft.Extensions.Caching.Distributed;

namespace CacheStampedeGuard;

/// <summary>
/// <see cref="IEnvelopeStore"/> over an <see cref="IDistributedCache"/>.
/// </summary>
public sealed class DistributedCacheEnvelopeStore : IEnvelopeStore
{
    private readonly IDistributedCache _cache;

    /// <summary>Wraps <paramref name="cache"/>.</summary>
    public DistributedCacheEnvelopeStore(IDistributedCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        _cache = cache;
    }

    /// <inheritdoc />
    public async ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken)
        => await _cache.GetAsync(key, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask SetAsync(string key, byte[] payload, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        var options = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = timeToLive };
        await _cache.SetAsync(key, payload, options, cancellationToken).ConfigureAwait(false);
    }
}
