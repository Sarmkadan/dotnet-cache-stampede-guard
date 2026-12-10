using CacheStampedeGuard;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Time.Testing;

namespace CacheStampedeGuard.Tests;

internal sealed class FixedRandom
{
    public double Value { get; set; } = 0.5;

    public double Next() => Value;
}

internal sealed class GuardFixture : IDisposable
{
    public GuardFixture(StampedeGuardPolicy? policy = null)
    {
        Time = new FakeTimeProvider(new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero));
        Store = new InMemoryEnvelopeStore(Time);
        Guard = new StampedeGuard(
            new StampedeGuardOptions
            {
                DefaultPolicy = policy ?? new StampedeGuardPolicy
                {
                    SoftTtl = TimeSpan.FromMinutes(1),
                    HardTtl = TimeSpan.FromMinutes(5),
                    EarlyRefresh = null,
                    JitterRatio = 0,
                },
                RandomSource = Random.Next,
            },
            Time);
    }

    public FakeTimeProvider Time { get; }

    public InMemoryEnvelopeStore Store { get; }

    public FixedRandom Random { get; } = new();

    public StampedeGuard Guard { get; }

    public int Calls { get; private set; }

    public Func<CancellationToken, ValueTask<string?>> Counting(string value)
        => _ =>
        {
            Calls++;
            return ValueTask.FromResult<string?>(value);
        };

    public void Dispose() => Guard.Dispose();
}

internal sealed class FakeHybridCache : HybridCache
{
    private readonly Dictionary<string, object?> _items = new(StringComparer.Ordinal);

    public int Writes { get; private set; }

    public override async ValueTask<T> GetOrCreateAsync<TState, T>(
        string key,
        TState state,
        Func<TState, CancellationToken, ValueTask<T>> factory,
        HybridCacheEntryOptions? options = null,
        IEnumerable<string>? tags = null,
        CancellationToken cancellationToken = default)
    {
        if (_items.TryGetValue(key, out var existing))
        {
            return (T)existing!;
        }

        var value = await factory(state, cancellationToken);
        var flags = options?.Flags ?? HybridCacheEntryFlags.None;
        if (!flags.HasFlag(HybridCacheEntryFlags.DisableLocalCacheWrite))
        {
            _items[key] = value;
        }

        return value;
    }

    public override ValueTask SetAsync<T>(string key, T value, HybridCacheEntryOptions? options = null, IEnumerable<string>? tags = null, CancellationToken cancellationToken = default)
    {
        Writes++;
        _items[key] = value;
        return ValueTask.CompletedTask;
    }

    public override ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        _items.Remove(key);
        return ValueTask.CompletedTask;
    }

    public override ValueTask RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    public bool Contains(string key) => _items.ContainsKey(key);
}
