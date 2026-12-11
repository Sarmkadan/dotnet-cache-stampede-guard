using Microsoft.Extensions.Time.Testing;

namespace CacheStampedeGuard.Tests;

public class InMemoryEnvelopeStoreTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Get_MissingKey_ReturnsNull()
    {
        var store = new InMemoryEnvelopeStore(new FakeTimeProvider(T0));

        var result = await store.GetAsync("missing", CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public async Task SetThenGet_ReturnsPayloadBytes()
    {
        var store = new InMemoryEnvelopeStore(new FakeTimeProvider(T0));

        await store.SetAsync("a", [1, 2, 3], TimeSpan.FromSeconds(10), CancellationToken.None);
        var result = await store.GetAsync("a", CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(new byte[] { 1, 2, 3 }, result);
    }

    [Fact]
    public async Task Entry_IsReadableUntilJustBeforeExpiry()
    {
        var time = new FakeTimeProvider(T0);
        var store = new InMemoryEnvelopeStore(time);
        await store.SetAsync("a", [7], TimeSpan.FromSeconds(10), CancellationToken.None);

        time.Advance(TimeSpan.FromSeconds(10) - TimeSpan.FromTicks(1));
        var result = await store.GetAsync("a", CancellationToken.None);

        Assert.Equal(new byte[] { 7 }, result);
    }

    [Fact]
    public async Task Entry_ExpiresExactlyAtTtl()
    {
        var time = new FakeTimeProvider(T0);
        var store = new InMemoryEnvelopeStore(time);
        await store.SetAsync("a", [7], TimeSpan.FromSeconds(10), CancellationToken.None);

        time.Advance(TimeSpan.FromSeconds(10));
        var result = await store.GetAsync("a", CancellationToken.None);

        Assert.Null(result);
    }

    [Fact]
    public async Task ExpiredEntry_IsCountedUntilRead_ThenRemoved()
    {
        var time = new FakeTimeProvider(T0);
        var store = new InMemoryEnvelopeStore(time);
        await store.SetAsync("a", [7], TimeSpan.FromSeconds(10), CancellationToken.None);

        time.Advance(TimeSpan.FromSeconds(11));
        Assert.Equal(1, store.Count);

        var result = await store.GetAsync("a", CancellationToken.None);

        Assert.Null(result);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public async Task Overwrite_ReplacesPayloadAndRestartsTtl()
    {
        var time = new FakeTimeProvider(T0);
        var store = new InMemoryEnvelopeStore(time);
        await store.SetAsync("a", [1], TimeSpan.FromSeconds(10), CancellationToken.None);

        time.Advance(TimeSpan.FromSeconds(8));
        await store.SetAsync("a", [2, 2], TimeSpan.FromSeconds(10), CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(8));

        var result = await store.GetAsync("a", CancellationToken.None);

        Assert.Equal(new byte[] { 2, 2 }, result);
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public async Task Remove_ExistingKey_ReturnsTrue_ThenFalse()
    {
        var store = new InMemoryEnvelopeStore(new FakeTimeProvider(T0));
        await store.SetAsync("a", [1], TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.True(store.Remove("a"));
        Assert.False(store.Remove("a"));
        Assert.Null(await store.GetAsync("a", CancellationToken.None));
    }

    [Fact]
    public async Task Keys_AreOrdinalCaseSensitive()
    {
        var store = new InMemoryEnvelopeStore(new FakeTimeProvider(T0));
        await store.SetAsync("K", [1], TimeSpan.FromSeconds(10), CancellationToken.None);
        await store.SetAsync("k", [2], TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.Equal(new byte[] { 1 }, await store.GetAsync("K", CancellationToken.None));
        Assert.Equal(new byte[] { 2 }, await store.GetAsync("k", CancellationToken.None));
        Assert.Equal(2, store.Count);
    }

    [Fact]
    public async Task KeysWithUnicodeAndWhitespace_AreDistinct()
    {
        var store = new InMemoryEnvelopeStore(new FakeTimeProvider(T0));
        await store.SetAsync("menu:1", [1], TimeSpan.FromSeconds(10), CancellationToken.None);
        await store.SetAsync("menu:1 ", [2], TimeSpan.FromSeconds(10), CancellationToken.None);
        await store.SetAsync("меню:1", [3], TimeSpan.FromSeconds(10), CancellationToken.None);

        Assert.Equal(new byte[] { 1 }, await store.GetAsync("menu:1", CancellationToken.None));
        Assert.Equal(new byte[] { 2 }, await store.GetAsync("menu:1 ", CancellationToken.None));
        Assert.Equal(new byte[] { 3 }, await store.GetAsync("меню:1", CancellationToken.None));
        Assert.Equal(3, store.Count);
    }

    [Fact]
    public async Task EmptyPayload_RoundTrips()
    {
        var store = new InMemoryEnvelopeStore(new FakeTimeProvider(T0));
        await store.SetAsync("empty", [], TimeSpan.FromSeconds(10), CancellationToken.None);

        var result = await store.GetAsync("empty", CancellationToken.None);

        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public async Task DefaultConstructor_UsesSystemClock()
    {
        var store = new InMemoryEnvelopeStore();
        await store.SetAsync("long", [1], TimeSpan.FromHours(1), CancellationToken.None);
        await store.SetAsync("short", [2], TimeSpan.FromTicks(1), CancellationToken.None);

        Assert.Equal(new byte[] { 1 }, await store.GetAsync("long", CancellationToken.None));

        await Task.Delay(20);

        Assert.Null(await store.GetAsync("short", CancellationToken.None));
    }

    [Fact]
    public async Task AsyncMethods_CompleteSynchronously()
    {
        var store = new InMemoryEnvelopeStore(new FakeTimeProvider(T0));
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var set = store.SetAsync("a", [1], TimeSpan.FromSeconds(10), cts.Token);
        var get = store.GetAsync("a", cts.Token);

        Assert.True(set.IsCompletedSuccessfully);
        Assert.True(get.IsCompletedSuccessfully);
        Assert.Equal(new byte[] { 1 }, await get);
    }

    [Fact]
    public async Task ParallelWritersAndReaders_DoNotCorruptState()
    {
        const int writers = 16;
        const int operationsPerWriter = 2000;
        const int keyCount = 64;
        var store = new InMemoryEnvelopeStore(new FakeTimeProvider(T0));
        var keys = Enumerable.Range(0, keyCount).Select(i => $"shared:{i}").ToArray();

        var tasks = Enumerable.Range(0, writers).Select(writer => Task.Run(async () =>
        {
            var payload = Enumerable.Repeat((byte)writer, 8).ToArray();
            for (var i = 0; i < operationsPerWriter; i++)
            {
                var key = keys[(writer * 31 + i) % keyCount];
                switch (i % 3)
                {
                    case 0:
                        await store.SetAsync(key, payload, TimeSpan.FromHours(1), CancellationToken.None);
                        break;
                    case 1:
                        var read = await store.GetAsync(key, CancellationToken.None);
                        if (read is not null)
                        {
                            Assert.Equal(8, read.Length);
                            Assert.All(read, b => Assert.Equal(read[0], b));
                        }
                        break;
                    default:
                        store.Remove(key);
                        break;
                }
            }
        })).ToArray();

        await Task.WhenAll(tasks);
    }

    [Fact]
    public async Task DistinctKeys_AllRetained()
    {
        const int keyCount = 10_000;
        var store = new InMemoryEnvelopeStore(new FakeTimeProvider(T0));

        for (var i = 0; i < keyCount; i++)
        {
            await store.SetAsync($"key:{i}", [(byte)(i & 0xFF)], TimeSpan.FromHours(1), CancellationToken.None);
        }

        Assert.Equal(keyCount, store.Count);
        for (var i = 0; i < 100; i++)
        {
            var index = i * 100;
            var result = await store.GetAsync($"key:{index}", CancellationToken.None);
            Assert.Equal(new[] { (byte)(index & 0xFF) }, result);
        }
    }
}
