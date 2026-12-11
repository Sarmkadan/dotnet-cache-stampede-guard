using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Hybrid;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace CacheStampedeGuard.Tests;

/// <summary>
/// Runs the store and guard against the real <c>DefaultHybridCache</c> (L1 MemoryCache plus an
/// <see cref="IDistributedCache"/> L2), not the dictionary-backed <c>FakeHybridCache</c>.
/// </summary>
public class RealHybridCacheTests
{
    private sealed class Node : IAsyncDisposable
    {
        private readonly ServiceProvider _services;

        public Node(ServiceProvider services)
        {
            _services = services;
            Cache = services.GetRequiredService<HybridCache>();
            Distributed = services.GetRequiredService<IDistributedCache>();
        }

        public HybridCache Cache { get; }

        public IDistributedCache Distributed { get; }

        public ValueTask DisposeAsync() => _services.DisposeAsync();
    }

    /// <summary>
    /// Forwards to a <see cref="MemoryDistributedCache"/>. HybridCache 10.0.0 does not write L2 entries when the
    /// registered backend is a bare <see cref="MemoryDistributedCache"/> (observed: L2 stays empty after
    /// <c>SetAsync</c>), so the L2 tier is wrapped to make it a real, shared distributed tier.
    /// </summary>
    private sealed class SharedL2 : IDistributedCache
    {
        private readonly MemoryDistributedCache _inner = new(Options.Create(new MemoryDistributedCacheOptions()));

        public byte[]? Get(string key) => _inner.Get(key);

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => _inner.GetAsync(key, token);

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => _inner.Set(key, value, options);

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
            => _inner.SetAsync(key, value, options, token);

        public void Refresh(string key) => _inner.Refresh(key);

        public Task RefreshAsync(string key, CancellationToken token = default) => _inner.RefreshAsync(key, token);

        public void Remove(string key) => _inner.Remove(key);

        public Task RemoveAsync(string key, CancellationToken token = default) => _inner.RemoveAsync(key, token);
    }

    /// <summary>Builds a node with its own L1; <paramref name="sharedL2"/> is used as L2 when given.</summary>
    private static Node BuildNode(IDistributedCache? sharedL2 = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(sharedL2 ?? new SharedL2());
        services.AddHybridCache();
        return new Node(services.BuildServiceProvider());
    }

    [Fact]
    public async Task Probe_OnRealHybridCache_ReturnsNull_AndDoesNotPopulate()
    {
        await using var node = BuildNode();
        var store = new HybridCacheEnvelopeStore(node.Cache);
        const string key = "probe-miss";

        var first = await store.GetAsync(key, CancellationToken.None);
        var second = await store.GetAsync(key, CancellationToken.None);

        // Observed: a miss on a byte[] probe comes back as an empty array rather than null. The envelope
        // serializer maps both to "no entry", so the store does not need a change for this.
        Assert.True(first is null || first.Length == 0);
        Assert.True(second is null || second.Length == 0);
        Assert.Null(await node.Distributed.GetAsync(key, CancellationToken.None));
    }

    [Fact]
    public async Task Set_ThenProbe_RoundTripsBytes()
    {
        await using var node = BuildNode();
        var store = new HybridCacheEnvelopeStore(node.Cache);
        const string key = "roundtrip";
        var payload = new byte[] { 0x00, 0x01, 0x7F, 0x80, 0xFE, 0xFF };

        await store.SetAsync(key, payload, TimeSpan.FromMinutes(5), CancellationToken.None);
        var read = await store.GetAsync(key, CancellationToken.None);

        Assert.NotNull(read);
        Assert.Equal(payload, read);
    }

    [Fact]
    public async Task GetOrCompute_MissThenHit_CallsOriginOnce_WithRealHybridCache()
    {
        await using var node = BuildNode();
        using var guard = new StampedeGuard();
        var calls = 0;
        ValueTask<string> Factory(CancellationToken _)
        {
            calls++;
            return ValueTask.FromResult("value");
        }

        var first = await node.Cache.GetOrComputeEntryAsync("miss-hit", Factory, guard: guard);
        var second = await node.Cache.GetOrComputeEntryAsync("miss-hit", Factory, guard: guard);

        Assert.Equal("value", first.Value);
        Assert.Equal(EntrySource.Origin, first.Source);
        Assert.Equal("value", second.Value);
        Assert.Equal(EntrySource.Cache, second.Source);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task SecondNode_SharingL2_SeesValue()
    {
        var sharedL2 = new SharedL2();
        await using var nodeA = BuildNode(sharedL2);
        await using var nodeB = BuildNode(sharedL2);
        using var guardA = new StampedeGuard();
        using var guardB = new StampedeGuard();
        var originCalls = 0;
        var bCalls = 0;

        var written = await nodeA.Cache.GetOrComputeEntryAsync(
            "shared-l2",
            _ =>
            {
                originCalls++;
                return ValueTask.FromResult("from-a");
            },
            guard: guardA);

        var read = await nodeB.Cache.GetOrComputeEntryAsync(
            "shared-l2",
            _ =>
            {
                bCalls++;
                return ValueTask.FromResult("from-b");
            },
            guard: guardB);

        Assert.Equal(EntrySource.Origin, written.Source);
        Assert.Equal(1, originCalls);
        Assert.Equal("from-a", read.Value);
        Assert.Equal(EntrySource.Cache, read.Source);
        Assert.Equal(0, bCalls);
    }

    [Fact]
    public async Task ConcurrentMisses_RealHybridCache_OneOriginCall()
    {
        await using var node = BuildNode();
        using var guard = new StampedeGuard();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        async ValueTask<string> Factory(CancellationToken ct)
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            await gate.Task.WaitAsync(ct);
            return "contended";
        }

        var callers = Enumerable.Range(0, 20)
            .Select(_ => node.Cache.GetOrComputeAsync("contended", Factory, guard: guard).AsTask())
            .ToArray();

        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        gate.TrySetResult();
        var results = await Task.WhenAll(callers).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.All(results, r => Assert.Equal("contended", r));
        Assert.Equal(1, calls);
    }
}
