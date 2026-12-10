namespace CacheStampedeGuard.Tests;

public class CoalescingGateTests
{
    [Fact]
    public async Task ConcurrentCallers_ShareOneExecution()
    {
        var gate = new CoalescingGate();
        var release = new TaskCompletionSource<int>();
        var runs = 0;
        Task<int> Work()
        {
            Interlocked.Increment(ref runs);
            return release.Task;
        }

        var callers = Enumerable.Range(0, 10).Select(_ => gate.RunAsync("k", Work)).ToArray();
        Assert.True(gate.IsInFlight("k"));
        release.SetResult(7);
        var results = await Task.WhenAll(callers);

        Assert.Equal(1, runs);
        Assert.All(results, r => Assert.Equal(7, r.Value));
        Assert.Equal(9, results.Count(r => r.Coalesced));
        Assert.Equal(0, gate.InFlightCount);
    }

    [Fact]
    public async Task DifferentKeys_RunIndependently()
    {
        var gate = new CoalescingGate();
        var a = await gate.RunAsync("a", () => Task.FromResult(1));
        var b = await gate.RunAsync("b", () => Task.FromResult(2));
        Assert.Equal((1, false), a);
        Assert.Equal((2, false), b);
    }

    [Fact]
    public async Task Failure_PropagatesToWaiters_AndClearsKey()
    {
        var gate = new CoalescingGate();
        var release = new TaskCompletionSource<int>();
        var leader = gate.RunAsync("k", () => release.Task);
        var follower = gate.RunAsync("k", () => Task.FromResult(0));
        release.SetException(new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => leader);
        await Assert.ThrowsAsync<InvalidOperationException>(() => follower);
        Assert.False(gate.IsInFlight("k"));

        var next = await gate.RunAsync("k", () => Task.FromResult(5));
        Assert.Equal(5, next.Value);
    }

    [Fact]
    public async Task WaiterCancellation_DoesNotCancelLeader()
    {
        var gate = new CoalescingGate();
        var release = new TaskCompletionSource<int>();
        var leader = gate.RunAsync("k", () => release.Task);
        using var cts = new CancellationTokenSource();
        var follower = gate.RunAsync("k", () => Task.FromResult(0), cts.Token);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => follower);
        release.SetResult(3);
        Assert.Equal(3, (await leader).Value);
    }

    [Fact]
    public async Task LeaderCancellation_DoesNotCancelWork_WhileFollowerWaits()
    {
        var gate = new CoalescingGate();
        var release = new TaskCompletionSource<int>();
        CancellationToken workToken = default;
        Task<int> Work(CancellationToken token)
        {
            workToken = token;
            return release.Task;
        }

        using var leaderCts = new CancellationTokenSource();
        var leader = gate.RunAsync("k", Work, leaderCts.Token);
        var follower = gate.RunAsync("k", Work);
        await leaderCts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leader);
        Assert.False(workToken.IsCancellationRequested);
        Assert.True(gate.IsInFlight("k"));

        release.SetResult(9);
        var result = await follower;
        Assert.Equal((9, true), result);
    }

    [Fact]
    public async Task AllCallersCancelled_CancelsWorkToken_AndReleasesKey()
    {
        var gate = new CoalescingGate();
        var workFinished = new TaskCompletionSource();
        CancellationToken workToken = default;
        async Task<int> Work(CancellationToken token)
        {
            workToken = token;
            try
            {
                await Task.Delay(Timeout.Infinite, token);
                return 1;
            }
            finally
            {
                workFinished.TrySetResult();
            }
        }

        using var first = new CancellationTokenSource();
        using var second = new CancellationTokenSource();
        var a = gate.RunAsync("k", Work, first.Token);
        var b = gate.RunAsync("k", Work, second.Token);

        await first.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a);
        Assert.False(workToken.IsCancellationRequested);

        await second.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => b);
        Assert.True(workToken.IsCancellationRequested);
        await workFinished.Task;
        Assert.False(gate.IsInFlight("k"));

        var next = await gate.RunAsync("k", () => Task.FromResult(4));
        Assert.Equal((4, false), next);
    }
}
