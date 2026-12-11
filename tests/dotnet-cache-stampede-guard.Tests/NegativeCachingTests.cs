namespace CacheStampedeGuard.Tests;

public class NegativeCachingTests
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
    public async Task NegativeTtl_IsJittered()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { NegativeTtl = TimeSpan.FromSeconds(10), JitterRatio = 0.2 });
        f.Random.Value = 0.5;

        await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting(null!), policy);

        f.Time.Advance(TimeSpan.FromSeconds(10.5));
        var cached = await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting("found"), policy);
        Assert.Equal(EntrySource.Negative, cached.Source);
        Assert.Equal(1, f.Calls);

        f.Time.Advance(TimeSpan.FromSeconds(1));
        var expired = await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting("found"), policy);
        Assert.Equal("found", expired.Value);
        Assert.Equal(2, f.Calls);
    }

    [Fact]
    public async Task NegativeHit_ReportsAge()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { NegativeTtl = TimeSpan.FromSeconds(10) });
        await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting(null!), policy);

        f.Time.Advance(TimeSpan.FromSeconds(5));
        var hit = await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting("found"), policy);

        Assert.Equal(TimeSpan.FromSeconds(5), hit.Age);
        Assert.Null(hit.Value);
    }

    [Fact]
    public async Task NegativeEntry_IsNeverServedStale()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { NegativeTtl = TimeSpan.FromSeconds(10), StaleWhileRevalidate = true });
        await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting(null!), policy);

        f.Time.Advance(TimeSpan.FromSeconds(11));
        var entry = await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting("found"), policy);

        Assert.Equal("found", entry.Value);
        Assert.NotEqual(EntrySource.StaleWhileRevalidate, entry.Source);
        Assert.Equal(0, f.Guard.Metrics.StaleServeCount);
    }

    [Fact]
    public async Task NegativeEntry_DoesNotTriggerEarlyRefresh()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with
        {
            NegativeTtl = TimeSpan.FromSeconds(10),
            EarlyRefresh = new XFetchPolicy(1000),
        });
        f.Random.Value = 0.999999;

        await f.Guard.GetOrComputeEntryAsync(
            f.Store,
            "missing",
            ct =>
            {
                f.Time.Advance(TimeSpan.FromSeconds(5));
                return f.Counting(null!)(ct);
            },
            policy);
        f.Time.Advance(TimeSpan.FromSeconds(4));

        var entry = await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting("found"), policy);
        await f.Guard.WhenBackgroundIdleAsync();

        Assert.Equal(EntrySource.Negative, entry.Source);
        Assert.True(entry.IsNegative);
        Assert.Equal(0, f.Guard.Metrics.EarlyRefreshCount);
        Assert.Equal(1, f.Calls);
        Assert.Equal(0, f.Guard.PendingBackgroundRefreshes);
    }

    [Fact]
    public async Task NegativeThenPositive_UsesNormalTtls()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { NegativeTtl = TimeSpan.FromSeconds(10) });
        await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting(null!), policy);

        f.Time.Advance(TimeSpan.FromSeconds(11));
        var written = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("found"), policy);

        f.Time.Advance(TimeSpan.FromSeconds(30));
        var cached = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("other"), policy);

        f.Time.Advance(TimeSpan.FromMinutes(2));
        var stale = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("other"), policy);
        await f.Guard.WhenBackgroundIdleAsync();

        Assert.Equal("found", written.Value);
        Assert.Equal(EntrySource.Cache, cached.Source);
        Assert.Equal("found", cached.Value);
        Assert.False(cached.IsNegative);
        Assert.Equal(EntrySource.StaleWhileRevalidate, stale.Source);
        Assert.Equal("found", stale.Value);
    }

    [Fact]
    public async Task PositiveThenNull_WithoutNegativeTtl_KeepsServingOldValue()
    {
        using var f = new GuardFixture();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));
        f.Time.Advance(TimeSpan.FromMinutes(2));

        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting(null!));
        await f.Guard.WhenBackgroundIdleAsync();
        Assert.Equal(2, f.Calls);

        var next = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v3"));
        await f.Guard.WhenBackgroundIdleAsync();

        Assert.Equal(EntrySource.StaleWhileRevalidate, next.Source);
        Assert.Equal("v1", next.Value);
        Assert.False(next.IsNegative);
        Assert.Equal(1, f.Store.Count);
    }

    [Fact]
    public async Task PositiveThenNull_WithNegativeTtl_ReplacesValue()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { NegativeTtl = TimeSpan.FromSeconds(30) });
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"), policy);
        f.Time.Advance(TimeSpan.FromMinutes(2));

        var stale = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting(null!), policy);
        await f.Guard.WhenBackgroundIdleAsync();
        var next = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v3"), policy);

        Assert.Equal("v1", stale.Value);
        Assert.Equal(EntrySource.Negative, next.Source);
        Assert.True(next.IsNegative);
        Assert.Null(next.Value);
        Assert.Equal(2, f.Calls);
    }

    [Fact]
    public async Task ValueTypeZero_IsNotNegative()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { NegativeTtl = TimeSpan.FromSeconds(10) });
        var calls = 0;
        ValueTask<int> Zero(CancellationToken _)
        {
            calls++;
            return ValueTask.FromResult(0);
        }

        await f.Guard.GetOrComputeEntryAsync(f.Store, "zero", Zero, policy);
        var second = await f.Guard.GetOrComputeEntryAsync(f.Store, "zero", Zero, policy);

        Assert.Equal(EntrySource.Cache, second.Source);
        Assert.Equal(0, second.Value);
        Assert.False(second.IsNegative);
        Assert.Equal(1, calls);
        Assert.Equal(0, f.Guard.Metrics.NegativeHitCount);
    }

    [Fact]
    public async Task NullableValueTypeNull_IsNegative()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { NegativeTtl = TimeSpan.FromSeconds(10) });
        var calls = 0;
        ValueTask<int?> Null(CancellationToken _)
        {
            calls++;
            return ValueTask.FromResult<int?>(null);
        }

        await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", Null, policy);
        var second = await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", Null, policy);

        Assert.Equal(EntrySource.Negative, second.Source);
        Assert.True(second.IsNegative);
        Assert.Null(second.Value);
        Assert.Equal(1, calls);
        Assert.Equal(1, f.Guard.Metrics.NegativeHitCount);
    }

    [Fact]
    public async Task NegativeHits_AreCountedPerRead()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { NegativeTtl = TimeSpan.FromSeconds(10) });

        await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting(null!), policy);
        await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting("found"), policy);
        await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting("found"), policy);
        await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting("found"), policy);

        Assert.Equal(3, f.Guard.Metrics.NegativeHitCount);
        Assert.Equal(1, f.Guard.Metrics.OriginCallCount);
    }

    [Fact]
    public async Task NegativeEntry_IsStoredWithNegativeTtlExpiry()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { NegativeTtl = TimeSpan.FromSeconds(10) });
        await f.Guard.GetOrComputeEntryAsync(f.Store, "missing", f.Counting(null!), policy);

        f.Time.Advance(TimeSpan.FromSeconds(9));
        var beforeExpiry = await f.Store.GetAsync("missing", default);
        Assert.Equal(1, f.Store.Count);
        Assert.NotNull(beforeExpiry);

        f.Time.Advance(TimeSpan.FromSeconds(1));
        var atExpiry = await f.Store.GetAsync("missing", default);
        Assert.Null(atExpiry);
    }

    [Fact]
    public async Task ConcurrentNullMisses_AreCoalesced()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { NegativeTtl = TimeSpan.FromSeconds(10) });
        var release = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        ValueTask<string?> Origin(CancellationToken _)
        {
            Interlocked.Increment(ref calls);
            return new ValueTask<string?>(release.Task);
        }

        var reads = Enumerable.Range(0, 20)
            .Select(_ => f.Guard.GetOrComputeAsync(f.Store, "missing", Origin, policy).AsTask())
            .ToArray();
        release.SetResult(null);
        var values = await Task.WhenAll(reads);

        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.All(values, v => Assert.Null(v));
    }
}
