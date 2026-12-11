using Microsoft.Extensions.Caching.Distributed;

namespace CacheStampedeGuard;

/// <summary>
/// <see cref="IEnvelopeStore"/> over an <see cref="IDistributedCache"/>.
/// </summary>
public sealed class DistributedCacheEnvelopeStore : IEnvelopeStore, IEnvelopeStoreScope
{
    private static readonly TimeSpan MaxRelativeExpiration = TimeSpan.FromDays(3650);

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

    /// <summary>
    /// Writes <paramref name="payload"/> with an absolute expiry of <paramref name="timeToLive"/> from now.
    /// Lifetimes greater than 3650 days are written without an absolute expiry, because
    /// <see cref="IDistributedCache"/> implementations add the lifetime to the creation time and would overflow.
    /// </summary>
    /// <param name="key">The cache key.</param>
    /// <param name="payload">The envelope bytes.</param>
    /// <param name="timeToLive">Lifetime relative to now; values above 3650 days mean "no expiry".</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public async ValueTask SetAsync(string key, byte[] payload, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        var options = new DistributedCacheEntryOptions();
        if (timeToLive <= MaxRelativeExpiration)
        {
            options.AbsoluteExpirationRelativeToNow = timeToLive;
        }

        await _cache.SetAsync(key, payload, options, cancellationToken).ConfigureAwait(false);
    }

    object IEnvelopeStoreScope.Scope => _cache;
}
