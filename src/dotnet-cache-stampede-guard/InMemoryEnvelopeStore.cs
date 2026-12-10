using System.Collections.Concurrent;

namespace CacheStampedeGuard;

/// <summary>
/// Thread-safe in-memory <see cref="IEnvelopeStore"/> whose expiry follows a <see cref="TimeProvider"/>.
/// Used by the load simulator and handy in tests.
/// </summary>
public sealed class InMemoryEnvelopeStore : IEnvelopeStore
{
    private readonly ConcurrentDictionary<string, (byte[] Payload, DateTimeOffset ExpiresAt)> _items = new(StringComparer.Ordinal);
    private readonly TimeProvider _time;

    /// <summary>Creates a store using <paramref name="timeProvider"/> (system clock when null).</summary>
    public InMemoryEnvelopeStore(TimeProvider? timeProvider = null)
    {
        _time = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Gets the number of stored entries, including expired ones not yet read.</summary>
    public int Count => _items.Count;

    /// <inheritdoc />
    public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken)
    {
        if (_items.TryGetValue(key, out var item))
        {
            if (_time.GetUtcNow() < item.ExpiresAt)
            {
                return ValueTask.FromResult<byte[]?>(item.Payload);
            }

            _items.TryRemove(new KeyValuePair<string, (byte[], DateTimeOffset)>(key, item));
        }

        return ValueTask.FromResult<byte[]?>(null);
    }

    /// <inheritdoc />
    public ValueTask SetAsync(string key, byte[] payload, TimeSpan timeToLive, CancellationToken cancellationToken)
    {
        _items[key] = (payload, _time.GetUtcNow() + timeToLive);
        return ValueTask.CompletedTask;
    }

    /// <summary>Removes <paramref name="key"/>.</summary>
    public bool Remove(string key) => _items.TryRemove(key, out _);
}
