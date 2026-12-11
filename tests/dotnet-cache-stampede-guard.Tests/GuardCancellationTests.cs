namespace CacheStampedeGuard.Tests;

public class GuardCancellationTests
{
    private static StampedeGuardPolicy SyncPolicy() => new()
    {
        SoftTtl = TimeSpan.FromMinutes(1),
        HardTtl = TimeSpan.FromMinutes(5),
        EarlyRefresh = null,
        JitterRatio = 0,
        StaleWhileRevalidate = false,
        ServeStaleOnError = true,
    };

    [Fact]
    public async Task CancelledDuringSyncRecompute_WithStaleEntry_ThrowsOperationCanceled_NotStaleOnError()
    {
        using var f = new GuardFixture();
        var policy = SyncPolicy();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"), policy);
        f.Time.Advance(TimeSpan.FromMinutes(2));

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async ValueTask<string?> Blocking(CancellationToken ct)
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return "v2";
        }

        using var cts = new CancellationTokenSource();
        var call = f.Guard.GetOrComputeEntryAsync(f.Store, "k", Blocking, policy, cts.Token).AsTask();
        await entered.Task;
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.Equal(0, f.Guard.Metrics.StaleServeCount);
    }

    [Fact]
    public async Task FollowerCancelled_LeaderStillPopulatesCache()
    {
        using var f = new GuardFixture();
        var release = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        async ValueTask<string?> Factory(CancellationToken ct)
        {
            Interlocked.Increment(ref calls);
            entered.TrySetResult();
            return await release.Task.WaitAsync(ct);
        }

        var leader = f.Guard.GetOrComputeEntryAsync(f.Store, "k", Factory).AsTask();
        await entered.Task;

        using var followerCts = new CancellationTokenSource();
        var follower = f.Guard.GetOrComputeEntryAsync(f.Store, "k", Factory, null, followerCts.Token).AsTask();
        followerCts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => follower);

        release.SetResult("v1");
        var first = await leader;
        Assert.Equal(EntrySource.Origin, first.Source);
        Assert.Equal("v1", first.Value);

        var third = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", Factory);
        Assert.Equal(EntrySource.Cache, third.Source);
        Assert.Equal("v1", third.Value);
        Assert.Equal(1, calls);
    }

    // Current behaviour: InMemoryEnvelopeStore ignores the token, so a fresh hit is served even when the caller's
    // token is already cancelled. Cancellation is only observed where the guard actually waits (the gate, the origin).
    [Fact]
    public async Task AlreadyCancelledToken_OnFreshHit_StillReturnsCachedValue()
    {
        using var f = new GuardFixture();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var result = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"), null, cts.Token);

        Assert.Equal(EntrySource.Cache, result.Source);
        Assert.Equal("v1", result.Value);
        Assert.Equal(1, f.Calls);
    }

    // Current behaviour: the origin is started synchronously by the leader, before the caller's token is observed.
    // With a factory that completes synchronously, the flight finishes before the caller's WaitAsync checks the
    // already-cancelled token, so the call returns the value and the origin runs once. The token only reaches the
    // origin if the factory itself awaits it.
    [Fact]
    public async Task AlreadyCancelledToken_OnMiss_CurrentlyRunsOriginAndReturnsValue()
    {
        using var f = new GuardFixture();

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var result = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v1"), null, cts.Token);

        Assert.Equal(EntrySource.Origin, result.Source);
        Assert.Equal("v1", result.Value);
        Assert.Equal(1, f.Calls);
    }

    [Fact]
    public async Task FactoryThrowingOperationCanceled_WithoutCallerCancel_WithStaleEntry_Propagates()
    {
        using var f = new GuardFixture();
        var policy = SyncPolicy();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"), policy);
        f.Time.Advance(TimeSpan.FromMinutes(2));

        ValueTask<string?> Throwing(CancellationToken _) => throw new OperationCanceledException("origin gave up");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => f.Guard.GetOrComputeEntryAsync(f.Store, "k", Throwing, policy).AsTask());
        Assert.Equal(0, f.Guard.Metrics.StaleServeCount);
    }
}
