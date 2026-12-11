using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace CacheStampedeGuard.Tests;

public class CacheExtensionsTests
{
    private static MemoryDistributedCache NewDistributed() => new(Options.Create(new MemoryDistributedCacheOptions()));

    [Fact]
    public async Task DistributedCache_StoresEnvelope_AndServesFromCache()
    {
        var cache = NewDistributed();
        using var guard = new StampedeGuard();
        var calls = 0;
        ValueTask<int> Factory(CancellationToken _) => ValueTask.FromResult(++calls * 10);

        var a = await cache.GetOrComputeAsync("price", Factory, guard: guard);
        var b = await cache.GetOrComputeAsync("price", Factory, guard: guard);

        Assert.Equal(10, a);
        Assert.Equal(10, b);
        Assert.Equal(1, calls);
        Assert.NotNull(await cache.GetAsync("price"));
    }

    [Fact]
    public async Task DistributedCache_SeparateCacheInstances_DoNotShareInFlightWork()
    {
        var cacheA = NewDistributed();
        var cacheB = NewDistributed();
        using var guard = new StampedeGuard();
        var release = new TaskCompletionSource<string>();
        var calls = 0;
        ValueTask<string> Slow(CancellationToken _)
        {
            calls++;
            return new ValueTask<string>(release.Task);
        }

        var a = cacheA.GetOrComputeEntryAsync("k", Slow, guard: guard).AsTask();
        var b = cacheB.GetOrComputeEntryAsync("k", Slow, guard: guard).AsTask();
        release.SetResult("x");
        await Task.WhenAll(a, b);

        Assert.Equal(2, calls);
        Assert.Equal(EntrySource.Origin, (await b).Source);
    }

    [Fact]
    public async Task DistributedCache_HardTtlMaxValue_Works()
    {
        var cache = NewDistributed();
        using var guard = new StampedeGuard();
        var calls = 0;
        ValueTask<int> Factory(CancellationToken _) => ValueTask.FromResult(++calls == 1 ? 7 : -1);
        var policy = new StampedeGuardPolicy { SoftTtl = TimeSpan.FromMinutes(1), HardTtl = TimeSpan.MaxValue, JitterRatio = 0, EarlyRefresh = null };

        var first = await cache.GetOrComputeEntryAsync("forever", Factory, policy, guard);
        var second = await cache.GetOrComputeEntryAsync("forever", Factory, policy, guard);

        Assert.Equal(EntrySource.Origin, first.Source);
        Assert.Equal(EntrySource.Cache, second.Source);
        Assert.Equal(7, second.Value);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task DistributedCacheEnvelopeStore_HugeTtl_StoresWithoutExpiry()
    {
        var store = new DistributedCacheEnvelopeStore(NewDistributed());

        await store.SetAsync("k", [1], TimeSpan.MaxValue, CancellationToken.None);

        Assert.Equal([1], await store.GetAsync("k", CancellationToken.None));
    }

    [Fact]
    public async Task HybridCache_ProbeDoesNotPopulate_AndSetWritesEnvelope()
    {
        var cache = new FakeHybridCache();
        using var guard = new StampedeGuard();
        var calls = 0;

        var first = await cache.GetOrComputeAsync("menu", _ => ValueTask.FromResult($"menu-{++calls}"), guard: guard);
        var second = await cache.GetOrComputeEntryAsync("menu", _ => ValueTask.FromResult($"menu-{++calls}"), guard: guard);

        Assert.Equal("menu-1", first);
        Assert.Equal("menu-1", second.Value);
        Assert.Equal(EntrySource.Cache, second.Source);
        Assert.Equal(1, cache.Writes);
    }

    [Fact]
    public async Task DistributedStore_MaxValueTtl_DoesNotThrow()
    {
        var store = new DistributedCacheEnvelopeStore(NewDistributed());

        await store.SetAsync("k", new byte[] { 1 }, TimeSpan.MaxValue, default);

        Assert.Equal(new byte[] { 1 }, await store.GetAsync("k", default));
    }

    [Fact]
    public async Task HybridStore_MaxValueTtl_IsClamped()
    {
        var cache = new RecordingHybridCache();
        var store = new HybridCacheEnvelopeStore(cache);

        await store.SetAsync("max", new byte[] { 1 }, TimeSpan.MaxValue, default);
        await store.SetAsync("short", new byte[] { 2 }, TimeSpan.FromMinutes(5), default);

        Assert.Equal(TimeSpan.FromDays(3650), cache.Recorded["max"].Expiration);
        Assert.Equal(TimeSpan.FromDays(3650), cache.Recorded["max"].LocalCacheExpiration);
        Assert.Equal(TimeSpan.FromMinutes(5), cache.Recorded["short"].Expiration);
        Assert.Equal(TimeSpan.FromMinutes(5), cache.Recorded["short"].LocalCacheExpiration);
    }

    [Fact]
    public async Task HybridCache_MissingKey_IsNotCreatedByProbe()
    {
        var cache = new FakeHybridCache();
        var store = new HybridCacheEnvelopeStore(cache);
        Assert.Null(await store.GetAsync("nope", CancellationToken.None));
        Assert.False(cache.Contains("nope"));
    }

    [Fact]
    public async Task SeparateStoreWrappers_OverSameDistributedCache_Coalesce()
    {
        var cache = NewDistributed();
        using var guard = new StampedeGuard();
        var release = new TaskCompletionSource<string>();
        var calls = 0;
        ValueTask<string> Slow(CancellationToken _)
        {
            calls++;
            return new ValueTask<string>(release.Task);
        }

        var a = guard.GetOrComputeEntryAsync(new DistributedCacheEnvelopeStore(cache), "k", Slow).AsTask();
        var b = guard.GetOrComputeEntryAsync(new DistributedCacheEnvelopeStore(cache), "k", Slow).AsTask();
        release.SetResult("x");
        var results = await Task.WhenAll(a, b);

        Assert.Equal(1, calls);
        Assert.Single(results, r => r.Source == EntrySource.Origin);
        Assert.Single(results, r => r.Source == EntrySource.Coalesced);
        Assert.All(results, r => Assert.Equal("x", r.Value));
    }

    [Fact]
    public async Task StoreWrapper_And_ExtensionMethod_Coalesce()
    {
        var cache = NewDistributed();
        using var guard = new StampedeGuard();
        var release = new TaskCompletionSource<string>();
        var calls = 0;
        ValueTask<string> Slow(CancellationToken _)
        {
            calls++;
            return new ValueTask<string>(release.Task);
        }

        var a = guard.GetOrComputeEntryAsync(new DistributedCacheEnvelopeStore(cache), "k", Slow).AsTask();
        var b = cache.GetOrComputeEntryAsync("k", Slow, guard: guard).AsTask();
        release.SetResult("x");
        var results = await Task.WhenAll(a, b);

        Assert.Equal(1, calls);
        Assert.All(results, r => Assert.Equal("x", r.Value));
    }

    [Fact]
    public async Task SeparateStoreWrappers_OverSameHybridCache_Coalesce()
    {
        var cache = new FakeHybridCache();
        using var guard = new StampedeGuard();
        var release = new TaskCompletionSource<string>();
        var calls = 0;
        ValueTask<string> Slow(CancellationToken _)
        {
            calls++;
            return new ValueTask<string>(release.Task);
        }

        var a = guard.GetOrComputeEntryAsync(new HybridCacheEnvelopeStore(cache), "k", Slow).AsTask();
        var b = guard.GetOrComputeEntryAsync(new HybridCacheEnvelopeStore(cache), "k", Slow).AsTask();
        release.SetResult("x");
        var results = await Task.WhenAll(a, b);

        Assert.Equal(1, calls);
        Assert.Single(results, r => r.Source == EntrySource.Origin);
        Assert.Single(results, r => r.Source == EntrySource.Coalesced);
        Assert.All(results, r => Assert.Equal("x", r.Value));
    }

    [Fact]
    public async Task SeparateCaches_StillDoNotCoalesce()
    {
        var cacheA = NewDistributed();
        var cacheB = NewDistributed();
        using var guard = new StampedeGuard();
        var release = new TaskCompletionSource<string>();
        var calls = 0;
        ValueTask<string> Slow(CancellationToken _)
        {
            calls++;
            return new ValueTask<string>(release.Task);
        }

        var a = guard.GetOrComputeEntryAsync(new DistributedCacheEnvelopeStore(cacheA), "k", Slow).AsTask();
        var b = guard.GetOrComputeEntryAsync(new DistributedCacheEnvelopeStore(cacheB), "k", Slow).AsTask();
        release.SetResult("x");
        await Task.WhenAll(a, b);

        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task NullStore_ThrowsArgumentNullException()
    {
        using var guard = new StampedeGuard();

        await Assert.ThrowsAsync<ArgumentNullException>(async () => await guard.GetOrComputeEntryAsync<int>((IEnvelopeStore)null!, "k", _ => ValueTask.FromResult(1)));
    }

    private sealed class RecordingHybridCache : HybridCache
    {
        public Dictionary<string, HybridCacheEntryOptions> Recorded { get; } = new(StringComparer.Ordinal);

        public override ValueTask<T> GetOrCreateAsync<TState, T>(
            string key,
            TState state,
            Func<TState, CancellationToken, ValueTask<T>> factory,
            HybridCacheEntryOptions? options = null,
            IEnumerable<string>? tags = null,
            CancellationToken cancellationToken = default)
            => factory(state, cancellationToken);

        public override ValueTask SetAsync<T>(string key, T value, HybridCacheEntryOptions? options = null, IEnumerable<string>? tags = null, CancellationToken cancellationToken = default)
        {
            Recorded[key] = options!;
            return ValueTask.CompletedTask;
        }

        public override ValueTask RemoveAsync(string key, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

        public override ValueTask RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }
}
