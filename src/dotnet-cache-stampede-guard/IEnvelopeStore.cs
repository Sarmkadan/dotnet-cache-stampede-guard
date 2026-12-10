namespace CacheStampedeGuard;

/// <summary>
/// Minimal byte-level storage used by <see cref="StampedeGuard"/>. Adapters exist for
/// <c>IDistributedCache</c>, <c>HybridCache</c> and an in-memory store.
/// </summary>
public interface IEnvelopeStore
{
    /// <summary>Reads the raw envelope bytes for <paramref name="key"/>, or <c>null</c> when absent.</summary>
    ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken);

    /// <summary>Writes raw envelope bytes that the store may evict after <paramref name="timeToLive"/>.</summary>
    ValueTask SetAsync(string key, byte[] payload, TimeSpan timeToLive, CancellationToken cancellationToken);
}
