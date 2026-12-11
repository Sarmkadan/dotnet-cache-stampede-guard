namespace CacheStampedeGuard.Tests;

public class StampedeGuardBoundaryTests
{
    private static readonly TimeSpan Tick = TimeSpan.FromTicks(1);
    private static readonly TimeSpan TenSeconds = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan OneMinute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromMinutes(5);

    private static StampedeGuardPolicy Policy(Func<StampedeGuardPolicy, StampedeGuardPolicy>? tweak = null)
    {
        var policy = new StampedeGuardPolicy
        {
            SoftTtl = OneMinute,
            HardTtl = FiveMinutes,
            EarlyRefresh = null,
            JitterRatio = 0,
        };
        return tweak is null ? policy : tweak(policy);
    }

    // Origin that consumes TenSeconds of fake time before returning, so TTLs are measured from its end.
    private static Func<CancellationToken, ValueTask<string?>> Slow(GuardFixture f, string value)
        => async _ =>
        {
            f.Time.Advance(TenSeconds);
            return value;
        };

    [Fact]
    public async Task OneTickBeforeSoftExpiry_IsFresh()
    {
        using var f = new GuardFixture();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));
        f.Time.Advance(OneMinute - Tick);

        var entry = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"));

        Assert.Equal(EntrySource.Cache, entry.Source);
        Assert.Equal("v1", entry.Value);
        Assert.Equal(OneMinute - Tick, entry.Age);
        Assert.Equal(1, f.Calls);
    }

    [Fact]
    public async Task ExactlyAtSoftExpiry_IsStale()
    {
        using var f = new GuardFixture();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));
        f.Time.Advance(OneMinute);

        var stale = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"));
        await f.Guard.WhenBackgroundIdleAsync();
        var fresh = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v3"));

        Assert.Equal(EntrySource.StaleWhileRevalidate, stale.Source);
        Assert.True(stale.IsStale);
        Assert.Equal("v1", stale.Value);
        Assert.Equal(OneMinute, stale.Age);
        Assert.Equal(EntrySource.Cache, fresh.Source);
        Assert.Equal("v2", fresh.Value);
        Assert.Equal(2, f.Calls);
    }

    [Fact]
    public async Task OneTickBeforeHardExpiry_StillServedStale()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { StaleWhileRevalidate = false });
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"), policy);
        f.Time.Advance(FiveMinutes - Tick);

        var entry = await f.Guard.GetOrComputeEntryAsync<string?>(
            f.Store, "k", _ => throw new TimeoutException("db down"), policy);

        Assert.Equal(EntrySource.StaleOnError, entry.Source);
        Assert.Equal("v1", entry.Value);
        Assert.Equal(FiveMinutes - Tick, entry.Age);
        Assert.IsType<TimeoutException>(entry.Error);
    }

    [Fact]
    public async Task ExactlyAtHardExpiry_IsNeverServed()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { StaleWhileRevalidate = false });
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"), policy);
        f.Time.Advance(FiveMinutes);

        await Assert.ThrowsAsync<TimeoutException>(async () =>
            await f.Guard.GetOrComputeAsync<string?>(f.Store, "k", _ => throw new TimeoutException(), policy));

        var entry = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"), policy);

        Assert.Equal(EntrySource.Origin, entry.Source);
        Assert.Equal("v2", entry.Value);
    }

    [Fact]
    public async Task SoftEqualsHard_HasNoStaleWindow()
    {
        using var f = new GuardFixture();
        var policy = Policy(p => p with { HardTtl = OneMinute });
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"), policy);

        f.Time.Advance(OneMinute - Tick);
        var beforeBoundary = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"), policy);

        f.Time.Advance(Tick);
        var atBoundary = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v3"), policy);

        Assert.Equal(EntrySource.Cache, beforeBoundary.Source);
        Assert.Equal("v1", beforeBoundary.Value);
        Assert.Equal(EntrySource.Origin, atBoundary.Source);
        Assert.Equal("v3", atBoundary.Value);
        Assert.Equal(2, f.Calls);
        Assert.Equal(0, f.Guard.Metrics.StaleServeCount);
    }

    [Fact]
    public async Task Ttl_IsCountedFromEndOfOriginCall()
    {
        using var f = new GuardFixture();
        var start = f.Time.GetUtcNow();

        var first = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", Slow(f, "v1"));
        var immediate = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"));

        Assert.Equal(EntrySource.Origin, first.Source);
        Assert.Equal(EntrySource.Cache, immediate.Source);
        Assert.Equal("v1", immediate.Value);
        Assert.Equal(TimeSpan.Zero, immediate.Age);

        f.Time.Advance(OneMinute - Tick);
        var beforeSoft = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v3"));
        Assert.Equal(EntrySource.Cache, beforeSoft.Source);

        f.Time.Advance(Tick);
        var atSoft = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v4"));
        await f.Guard.WhenBackgroundIdleAsync();

        Assert.Equal(EntrySource.StaleWhileRevalidate, atSoft.Source);
        Assert.Equal("v1", atSoft.Value);
        Assert.Equal(OneMinute + TenSeconds, f.Time.GetUtcNow() - start);
    }

    [Fact]
    public async Task ComputeDuration_IsRecordedInEnvelope()
    {
        using var f = new GuardFixture();
        var start = f.Time.GetUtcNow();
        await f.Guard.GetOrComputeAsync(f.Store, "k", Slow(f, "v1"));

        var bytes = await f.Store.GetAsync("k", default);
        var envelope = new EnvelopeSerializer().Deserialize<string>(bytes);

        Assert.NotNull(envelope);
        Assert.Equal(TenSeconds, envelope.ComputeDuration);
        Assert.Equal(OneMinute, envelope.SoftTtl);
        Assert.Equal(FiveMinutes, envelope.HardTtl);
        Assert.Equal(start + TenSeconds, envelope.ComputedAt);
    }

    [Fact]
    public async Task StoreEntry_ExpiresWithHardTtl()
    {
        using var f = new GuardFixture();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));

        f.Time.Advance(FiveMinutes - Tick);
        Assert.NotNull(await f.Store.GetAsync("k", default));

        f.Time.Advance(Tick);
        Assert.Null(await f.Store.GetAsync("k", default));
    }

    [Fact]
    public async Task Refresh_RestartsBothTtls()
    {
        using var f = new GuardFixture();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));

        f.Time.Advance(TimeSpan.FromMinutes(2));
        var stale = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"));
        await f.Guard.WhenBackgroundIdleAsync();

        // Refreshed at 2 min: soft expiry at 3 min, hard expiry at 7 min.
        f.Time.Advance(OneMinute - Tick);
        var fresh = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v3"));

        f.Time.Advance(TimeSpan.FromMinutes(4));
        var stillStale = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v4"));
        await f.Guard.WhenBackgroundIdleAsync();

        Assert.Equal(EntrySource.StaleWhileRevalidate, stale.Source);
        Assert.Equal("v1", stale.Value);
        Assert.Equal(EntrySource.Cache, fresh.Source);
        Assert.Equal("v2", fresh.Value);
        Assert.Equal(EntrySource.StaleWhileRevalidate, stillStale.Source);
        Assert.Equal("v2", stillStale.Value);
    }

    [Fact]
    public async Task PerCallPolicy_AppliesOnlyToNewWrites()
    {
        using var f = new GuardFixture();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));
        f.Time.Advance(TimeSpan.FromSeconds(30));

        var shortSoft = Policy(p => p with { SoftTtl = TenSeconds });
        var entry = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"), shortSoft);

        Assert.Equal(EntrySource.Cache, entry.Source);
        Assert.Equal("v1", entry.Value);
        Assert.Equal(TimeSpan.FromSeconds(30), entry.Age);
        Assert.Equal(1, f.Calls);
    }
}
