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
}
