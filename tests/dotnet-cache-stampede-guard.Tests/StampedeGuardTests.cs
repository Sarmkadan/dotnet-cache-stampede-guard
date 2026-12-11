using Microsoft.Extensions.Time.Testing;

namespace CacheStampedeGuard.Tests;

public class StampedeGuardTests
{
    private static StampedeGuardPolicy Policy(Func<StampedeGuardPolicy, StampedeGuardPolicy>? tweak = null)
    {
        var policy = new StampedeGuardPolicy
        {
            SoftTtl = TimeSpan.FromMinutes(1),
            HardTtl = TimeSpan.FromMinutes(5),
            EarlyRefresh = null,
            JitterRatio = 0,
        };
        return tweak is null ? policy : tweak(policy);
    }

    [Fact]
    public async Task Miss_CallsOrigin_ThenHitsCache()
    {
        using var f = new GuardFixture();
        var first = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v1"));
        f.Time.Advance(TimeSpan.FromSeconds(30));
        var second = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"));

        Assert.Equal(EntrySource.Origin, first.Source);
        Assert.Equal(EntrySource.Cache, second.Source);
        Assert.Equal("v1", second.Value);
        Assert.Equal(TimeSpan.FromSeconds(30), second.Age);
        Assert.Equal(1, f.Calls);
    }

    [Fact]
    public async Task SoftExpired_ServesStale_AndRefreshesInBackground()
    {
        using var f = new GuardFixture();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));
        f.Time.Advance(TimeSpan.FromMinutes(2));

        var stale = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"));
        await f.Guard.WhenBackgroundIdleAsync();
        var fresh = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v3"));

        Assert.Equal(EntrySource.StaleWhileRevalidate, stale.Source);
        Assert.True(stale.IsStale);
        Assert.Equal("v1", stale.Value);
        Assert.Equal(EntrySource.Cache, fresh.Source);
        Assert.Equal("v2", fresh.Value);
        Assert.Equal(1, f.Guard.Metrics.StaleServeCount);
    }

    [Fact]
    public async Task SoftExpired_WithoutSwr_RecomputesSynchronously()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { StaleWhileRevalidate = false });
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"), policy);
        f.Time.Advance(TimeSpan.FromMinutes(2));

        var entry = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"), policy);

        Assert.Equal(EntrySource.Origin, entry.Source);
        Assert.Equal("v2", entry.Value);
    }

    [Fact]
    public async Task OriginFailure_ServesStale_WhenAllowed()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { StaleWhileRevalidate = false });
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"), policy);
        f.Time.Advance(TimeSpan.FromMinutes(2));

        var entry = await f.Guard.GetOrComputeEntryAsync<string?>(
            f.Store, "k", _ => throw new TimeoutException("db down"), policy);

        Assert.Equal(EntrySource.StaleOnError, entry.Source);
        Assert.Equal("v1", entry.Value);
        Assert.IsType<TimeoutException>(entry.Error);
    }

    [Fact]
    public async Task OriginFailure_Throws_WhenServeStaleDisabled()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { StaleWhileRevalidate = false, ServeStaleOnError = false });
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"), policy);
        f.Time.Advance(TimeSpan.FromMinutes(2));

        await Assert.ThrowsAsync<TimeoutException>(async () =>
            await f.Guard.GetOrComputeAsync<string?>(f.Store, "k", _ => throw new TimeoutException(), policy));
    }

    [Fact]
    public async Task HardExpired_NeverServesStale()
    {
        using var f = new GuardFixture();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));
        f.Time.Advance(TimeSpan.FromMinutes(6));

        await Assert.ThrowsAsync<TimeoutException>(async () =>
            await f.Guard.GetOrComputeAsync<string?>(f.Store, "k", _ => throw new TimeoutException()));
    }

    [Fact]
    public async Task BackgroundRefreshFailure_IsSwallowed_AndCounted()
    {
        using var f = new GuardFixture();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));
        f.Time.Advance(TimeSpan.FromMinutes(2));

        var entry = await f.Guard.GetOrComputeEntryAsync<string?>(f.Store, "k", _ => throw new InvalidOperationException());
        await f.Guard.WhenBackgroundIdleAsync();

        Assert.Equal("v1", entry.Value);
        Assert.Equal(1, f.Guard.Metrics.RefreshFailureCount);
    }

    [Fact]
    public async Task StoreWriteFailure_StillReturnsOriginValue()
    {
        using var f = new GuardFixture();

        var entry = await f.Guard.GetOrComputeEntryAsync(new ThrowingStore(), "k", f.Counting("v"));

        Assert.Equal(EntrySource.Origin, entry.Source);
        Assert.Equal("v", entry.Value);
        Assert.Equal(1, f.Calls);
        Assert.Equal(1, f.Guard.Metrics.StoreWriteFailureCount);
    }

    [Fact]
    public async Task StoreWriteFailure_NegativeResult_StillReturnsNegative()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { NegativeTtl = TimeSpan.FromSeconds(10) });

        var entry = await f.Guard.GetOrComputeEntryAsync(new ThrowingStore(), "missing", f.Counting(null!), policy);

        Assert.Equal(EntrySource.Origin, entry.Source);
        Assert.True(entry.IsNegative);
        Assert.Null(entry.Value);
        Assert.Equal(1, f.Calls);
        Assert.Equal(1, f.Guard.Metrics.StoreWriteFailureCount);
    }

    [Fact]
    public async Task StoreWriteCancellation_Propagates()
    {
        using var f = new GuardFixture();
        using var cts = new CancellationTokenSource();
        var store = new ThrowingStore(token =>
        {
            cts.Cancel();
            return new OperationCanceledException(token);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await f.Guard.GetOrComputeEntryAsync(store, "k", f.Counting("v"), null, cts.Token));

        Assert.Equal(0, f.Guard.Metrics.StoreWriteFailureCount);
    }

    [Fact]
    public async Task ConcurrentMisses_AreCoalescedIntoOneOriginCall()
    {
        using var f = new GuardFixture();
        var release = new TaskCompletionSource<string?>();
        var calls = 0;
        ValueTask<string?> Slow(CancellationToken _)
        {
            Interlocked.Increment(ref calls);
            return new ValueTask<string?>(release.Task);
        }

        var tasks = Enumerable.Range(0, 20)
            .Select(_ => f.Guard.GetOrComputeEntryAsync(f.Store, "hot", Slow).AsTask())
            .ToArray();
        release.SetResult("v");
        var entries = await Task.WhenAll(tasks);

        Assert.Equal(1, calls);
        Assert.Equal(19, entries.Count(e => e.Source == EntrySource.Coalesced));
        Assert.Equal(19, f.Guard.Metrics.CoalescedWaitCount);
        Assert.All(entries, e => Assert.Equal("v", e.Value));
    }

    [Fact]
    public async Task ConcurrentMisses_AcrossThreads_OneOriginCallPerRound()
    {
        using var f = new GuardFixture();
        const int Callers = 64;
        const int Rounds = 200;
        for (var round = 0; round < Rounds; round++)
        {
            var key = "stress-" + round;
            var expected = "v" + round;
            var calls = 0;
            async ValueTask<string?> Origin(CancellationToken _)
            {
                Interlocked.Increment(ref calls);
                await Task.Yield();
                return expected;
            }

            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tasks = new Task<StaleEntry<string?>>[Callers];
            for (var i = 0; i < Callers; i++)
            {
                tasks[i] = Task.Run(async () =>
                {
                    await start.Task.ConfigureAwait(false);
                    return await f.Guard.GetOrComputeEntryAsync(f.Store, key, Origin).ConfigureAwait(false);
                });
            }

            start.SetResult();
            var entries = await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(1, calls);
            Assert.Equal(1, entries.Count(e => e.Source == EntrySource.Origin));
            Assert.All(entries, e => Assert.Equal(expected, e.Value));
        }
    }

    [Fact]
    public async Task DifferentValueTypes_SameKey_DoNotShareFlight()
    {
        using var f = new GuardFixture();
        var release = new TaskCompletionSource<string?>();
        var stringCalls = 0;
        var intCalls = 0;
        ValueTask<string?> SlowString(CancellationToken _)
        {
            Interlocked.Increment(ref stringCalls);
            return new ValueTask<string?>(release.Task);
        }

        ValueTask<int> FastInt(CancellationToken _)
        {
            Interlocked.Increment(ref intCalls);
            return ValueTask.FromResult(7);
        }

        var stringTask = f.Guard.GetOrComputeEntryAsync<string?>(f.Store, "k", SlowString).AsTask();
        while (Volatile.Read(ref stringCalls) == 0)
        {
            await Task.Yield();
        }

        var intEntry = await f.Guard.GetOrComputeEntryAsync<int>(f.Store, "k", FastInt).AsTask().WaitAsync(TimeSpan.FromSeconds(10));

        release.SetResult("s");
        var stringEntry = await stringTask;

        Assert.Equal(EntrySource.Origin, intEntry.Source);
        Assert.Equal(7, intEntry.Value);
        Assert.Equal(EntrySource.Origin, stringEntry.Source);
        Assert.Equal("s", stringEntry.Value);
        Assert.Equal(1, stringCalls);
        Assert.Equal(1, intCalls);
    }

    [Fact]
    public async Task SameValueType_SameKey_StillCoalesces()
    {
        using var f = new GuardFixture();
        var release = new TaskCompletionSource<string?>();
        var calls = 0;
        ValueTask<string?> Slow(CancellationToken _)
        {
            Interlocked.Increment(ref calls);
            return new ValueTask<string?>(release.Task);
        }

        var leader = f.Guard.GetOrComputeEntryAsync<string?>(f.Store, "k", Slow).AsTask();
        var follower = f.Guard.GetOrComputeEntryAsync<string?>(f.Store, "k", Slow).AsTask();
        release.SetResult("v");
        var entries = await Task.WhenAll(leader, follower);

        Assert.Equal(1, calls);
        Assert.Equal(EntrySource.Origin, entries[0].Source);
        Assert.Equal(EntrySource.Coalesced, entries[1].Source);
        Assert.All(entries, e => Assert.Equal("v", e.Value));
    }

    [Fact]
    public async Task LeaderCancels_FollowerStillGetsValue()
    {
        using var f = new GuardFixture();
        var release = new TaskCompletionSource<string?>();
        var calls = 0;
        CancellationToken originToken = default;
        ValueTask<string?> Slow(CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            originToken = token;
            return new ValueTask<string?>(release.Task);
        }

        using var leaderCts = new CancellationTokenSource();
        var leader = f.Guard.GetOrComputeEntryAsync(f.Store, "k", Slow, null, leaderCts.Token).AsTask();
        var follower = f.Guard.GetOrComputeEntryAsync(f.Store, "k", Slow).AsTask();
        await leaderCts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leader);
        Assert.False(originToken.IsCancellationRequested);

        release.SetResult("v");
        var entry = await follower;

        Assert.Equal("v", entry.Value);
        Assert.Equal(EntrySource.Coalesced, entry.Source);
        Assert.Equal(1, calls);
        Assert.Equal("v", await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("other")));
    }

    [Fact]
    public async Task AllCallersCancel_CancelsOriginToken_AndWritesNothing()
    {
        using var f = new GuardFixture();
        var originFinished = new TaskCompletionSource();
        CancellationToken originToken = default;
        async ValueTask<string?> Slow(CancellationToken token)
        {
            originToken = token;
            try
            {
                await Task.Delay(Timeout.Infinite, token);
                return "v";
            }
            finally
            {
                originFinished.TrySetResult();
            }
        }

        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var a = f.Guard.GetOrComputeEntryAsync(f.Store, "k", Slow, null, first.Token).AsTask();
        var b = f.Guard.GetOrComputeEntryAsync(f.Store, "k", Slow, null, second.Token).AsTask();

        await first.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a);
        Assert.False(originToken.IsCancellationRequested);

        await second.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b);
        Assert.True(originToken.IsCancellationRequested);

        await originFinished.Task;
        Assert.Equal(0, f.Store.Count);
    }

    [Fact]
    public async Task EarlyRefresh_TriggersBeforeSoftExpiry_ForExpensiveCompute()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { EarlyRefresh = XFetchPolicy.Default });
        await f.Guard.GetOrComputeAsync<string?>(f.Store, "k", _ =>
        {
            f.Time.Advance(TimeSpan.FromSeconds(10));
            return ValueTask.FromResult<string?>("v1");
        }, policy);

        f.Time.Advance(TimeSpan.FromSeconds(55));
        f.Random.Value = 0.5;
        var entry = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"), policy);

        Assert.Equal(EntrySource.Cache, entry.Source);
        Assert.Equal("v1", entry.Value);
        Assert.Equal(1, f.Calls);
        Assert.Equal(1, f.Guard.Metrics.EarlyRefreshCount);
        Assert.Equal("v2", await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v3"), policy));
    }

    [Fact]
    public async Task EarlyRefresh_DoesNotTrigger_ForCheapCompute()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { EarlyRefresh = XFetchPolicy.Default });
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"), policy);
        f.Time.Advance(TimeSpan.FromSeconds(59));

        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v2"), policy);

        Assert.Equal(1, f.Calls);
        Assert.Equal(0, f.Guard.Metrics.EarlyRefreshCount);
    }

    [Fact]
    public async Task NullResult_IsNegativelyCached_WithSeparateTtl()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { NegativeTtl = TimeSpan.FromSeconds(10) });
        var first = await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting(null!), policy);
        f.Time.Advance(TimeSpan.FromSeconds(5));
        var second = await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting("found"), policy);
        f.Time.Advance(TimeSpan.FromSeconds(6));
        var third = await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting("found"), policy);

        Assert.Equal(EntrySource.Origin, first.Source);
        Assert.True(first.IsNegative);
        Assert.Null(first.Value);
        Assert.True(second.IsNegative);
        Assert.Null(second.Value);
        Assert.Equal("found", third.Value);
        Assert.Equal(2, f.Calls);
        Assert.Equal(1, f.Guard.Metrics.NegativeHitCount);
    }

    [Fact]
    public async Task NullResult_IsNotCached_WithoutNegativeTtl()
    {
        using var f = new GuardFixture();
        await f.Guard.GetOrComputeAsync(f.Store, "missing", f.Counting(null!));
        await f.Guard.GetOrComputeAsync(f.Store, "missing", f.Counting(null!));
        Assert.Equal(2, f.Calls);
        Assert.Equal(0, f.Store.Count);
    }

    [Fact]
    public async Task EmptyList_IsNegative_WhenPredicateMatches()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with
        {
            NegativeTtl = TimeSpan.FromSeconds(10),
            IsNegative = o => o is List<int> { Count: 0 },
        });
        var calls = 0;
        ValueTask<List<int>> Empty(CancellationToken _)
        {
            calls++;
            return ValueTask.FromResult(new List<int>());
        }

        var first = await f.Guard.GetOrComputeEntryAsync(f.Store, "items", Empty, policy);
        var second = await f.Guard.GetOrComputeEntryAsync(f.Store, "items", Empty, policy);
        var nonEmpty = await f.Guard.GetOrComputeEntryAsync(f.Store, "other", _ => ValueTask.FromResult(new List<int> { 1 }), policy);

        Assert.Equal(EntrySource.Origin, first.Source);
        Assert.True(first.IsNegative);
        Assert.Null(first.Value);
        Assert.Equal(EntrySource.Negative, second.Source);
        Assert.True(second.IsNegative);
        Assert.Equal(1, calls);
        Assert.False(nonEmpty.IsNegative);
        Assert.Equal(new List<int> { 1 }, nonEmpty.Value);
    }

    [Fact]
    public async Task ValueTypeSentinel_IsNegative_AndCached()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with
        {
            NegativeTtl = TimeSpan.FromSeconds(10),
            IsNegative = o => o is -1,
        });
        var calls = 0;
        ValueTask<int> Sentinel(CancellationToken _)
        {
            calls++;
            return ValueTask.FromResult(-1);
        }

        var first = await f.Guard.GetOrComputeEntryAsync(f.Store, "sentinel", Sentinel, policy);
        var second = await f.Guard.GetOrComputeEntryAsync(f.Store, "sentinel", _ => ValueTask.FromResult(7), policy);

        Assert.Equal(EntrySource.Origin, first.Source);
        Assert.True(first.IsNegative);
        Assert.Equal(EntrySource.Negative, second.Source);
        Assert.True(second.IsNegative);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task SentinelValue_IsNotCached_WithoutNegativeTtl()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { IsNegative = o => o is -1 });

        var first = await f.Guard.GetOrComputeEntryAsync(f.Store, "sentinel", _ => ValueTask.FromResult(-1), policy);
        var second = await f.Guard.GetOrComputeEntryAsync(f.Store, "sentinel", _ => ValueTask.FromResult(7), policy);

        Assert.True(first.IsNegative);
        Assert.False(second.IsNegative);
        Assert.Equal(7, second.Value);
    }

    [Fact]
    public async Task Jitter_ExtendsTtlProportionally()
    {
        using var f = new GuardFixture();
        f.Random.Value = 0.5;
        var policy = Policy(p => p with { JitterRatio = 0.2 });
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"), policy);

        f.Time.Advance(TimeSpan.FromSeconds(65));
        Assert.Equal(EntrySource.Cache, (await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"), policy)).Source);
        f.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(EntrySource.StaleWhileRevalidate, (await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"), policy)).Source);
    }

    [Fact]
    public async Task RandomSource_NaN_DoesNotDisableCaching()
    {
        using var f = new GuardFixture(Policy(p => p with { JitterRatio = 0.1 }));
        f.Random.Value = double.NaN;

        var first = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v1"));
        var second = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"));

        Assert.Equal(EntrySource.Origin, first.Source);
        Assert.Equal(EntrySource.Cache, second.Source);
        Assert.Equal(1, f.Calls);
    }

    [Fact]
    public async Task RandomSource_Negative_NeverShortensTtl()
    {
        using var f = new GuardFixture(Policy(p => p with { JitterRatio = 0.1 }));
        f.Random.Value = -5;

        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));
        f.Time.Advance(TimeSpan.FromSeconds(59));
        var entry = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"));

        Assert.Equal(EntrySource.Cache, entry.Source);
        Assert.Equal(1, f.Calls);
    }

    [Fact]
    public async Task RandomSource_AboveOne_IsClampedBelowOne()
    {
        using var f = new GuardFixture(Policy(p => p with { JitterRatio = 0.1 }));
        f.Random.Value = 7;

        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));
        var stored = new EnvelopeSerializer().Deserialize<string>(await f.Store.GetAsync("k", default));

        Assert.NotNull(stored);
        Assert.True(stored.SoftTtl <= TimeSpan.FromSeconds(66), $"SoftTtl was {stored.SoftTtl}");
    }

    [Fact]
    public async Task CorruptPayload_IsTreatedAsMiss()
    {
        using var f = new GuardFixture();
        await f.Store.SetAsync("k", [1, 2, 3], TimeSpan.FromMinutes(1), CancellationToken.None);
        Assert.Equal("v", await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v")));
    }

    [Fact]
    public async Task OutOfRangeEnvelope_IsRecomputed()
    {
        using var f = new GuardFixture();
        await f.Store.SetAsync(
            "k",
            System.Text.Encoding.UTF8.GetBytes("{\"v\":\"x\",\"c\":-1,\"d\":0,\"s\":10,\"h\":10}"),
            TimeSpan.FromMinutes(1),
            CancellationToken.None);

        Assert.Equal("v", await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v")));
        Assert.Equal(1, f.Calls);
    }

    [Fact]
    public async Task StoredEnvelopeWithHugeTtl_IsServed_NotThrown()
    {
        var store = new DictionaryStore();
        var computedTicks = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.Zero).UtcTicks;
        store.Items["k"] = System.Text.Encoding.UTF8.GetBytes(
            $"{{\"v\":\"x\",\"c\":{computedTicks},\"d\":0,\"s\":600000000,\"h\":{long.MaxValue}}}");
        using var f = new GuardFixture();

        var entry = await f.Guard.GetOrComputeEntryAsync(store, "k", f.Counting("v"));

        Assert.Equal("x", entry.Value);
        Assert.Equal(EntrySource.Cache, entry.Source);
        Assert.Equal(0, f.Calls);
    }

    private sealed class ThrowingStore(Func<CancellationToken, Exception>? fault = null) : IEnvelopeStore
    {
        public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken)
            => ValueTask.FromResult<byte[]?>(null);

        public ValueTask SetAsync(string key, byte[] payload, TimeSpan timeToLive, CancellationToken cancellationToken)
            => ValueTask.FromException(fault?.Invoke(cancellationToken) ?? new InvalidOperationException("write failed"));
    }

    private sealed class DictionaryStore : IEnvelopeStore
    {
        public Dictionary<string, byte[]> Items { get; } = new(StringComparer.Ordinal);

        public ValueTask<byte[]?> GetAsync(string key, CancellationToken cancellationToken)
            => ValueTask.FromResult(Items.TryGetValue(key, out var payload) ? payload : null);

        public ValueTask SetAsync(string key, byte[] payload, TimeSpan timeToLive, CancellationToken cancellationToken)
        {
            Items[key] = payload;
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task KeyPrefix_IsAppliedToStoreKeys()
    {
        var store = new InMemoryEnvelopeStore();
        using var guard = new StampedeGuard(new StampedeGuardOptions { KeyPrefix = "app:" });
        await guard.GetOrComputeAsync(store, "k", _ => ValueTask.FromResult(1));
        Assert.NotNull(await store.GetAsync("app:k", CancellationToken.None));
        Assert.Null(await store.GetAsync("k", CancellationToken.None));
    }

    [Fact]
    public async Task EmptyKey_Throws()
    {
        using var f = new GuardFixture();
        await Assert.ThrowsAsync<ArgumentException>(async () => await f.Guard.GetOrComputeAsync(f.Store, "", f.Counting("v")));
    }

    [Fact]
    public async Task EntryWrittenByNodeWithClockAhead_ReportsZeroAge()
    {
        using var f = new GuardFixture();
        var aheadClock = new FakeTimeProvider(new DateTimeOffset(2026, 3, 1, 12, 0, 3, TimeSpan.Zero));
        using var writer = new StampedeGuard(new StampedeGuardOptions { DefaultPolicy = Policy() }, aheadClock);
        await writer.GetOrComputeAsync(f.Store, "k", _ => ValueTask.FromResult<string?>("v"));

        var entry = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("other"));

        Assert.Equal(EntrySource.Cache, entry.Source);
        Assert.Equal("v", entry.Value);
        Assert.Equal(TimeSpan.Zero, entry.Age);
    }

    [Fact]
    public async Task FutureDatedEnvelope_BeyondSkew_IsRecomputed()
    {
        using var f = new GuardFixture();
        var future = new CacheEnvelope<string>("old", f.Time.GetUtcNow().AddHours(1), TimeSpan.Zero, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5));
        await f.Store.SetAsync("k", new EnvelopeSerializer().Serialize(future), TimeSpan.FromMinutes(5), CancellationToken.None);

        var entry = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("new"));

        Assert.Equal(EntrySource.Origin, entry.Source);
        Assert.Equal("new", entry.Value);
    }

    [Fact]
    public async Task FutureDatedEnvelope_WithinSkew_IsServed()
    {
        using var f = new GuardFixture();
        var future = new CacheEnvelope<string>("old", f.Time.GetUtcNow().AddSeconds(10), TimeSpan.Zero, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5));
        await f.Store.SetAsync("k", new EnvelopeSerializer().Serialize(future), TimeSpan.FromMinutes(5), CancellationToken.None);

        var entry = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("new"));

        Assert.Equal(EntrySource.Cache, entry.Source);
        Assert.Equal("old", entry.Value);
    }

    [Fact]
    public void MaxClockSkew_Negative_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StampedeGuard(new StampedeGuardOptions { MaxClockSkew = TimeSpan.FromSeconds(-1) }));
    }
}
