using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CacheStampedeGuard.Tests;

public class StampedeGuardDisposeTests
{
    [Fact]
    public async Task SharedDispose_KeepsPublishingMetrics()
    {
        var shared = StampedeGuard.Shared;
        var measurements = 0;
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == StampedeGuardMetrics.MeterName && instrument.Name == "stampede_guard.origin_calls")
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) => Interlocked.Increment(ref measurements));
        listener.Start();

        shared.Dispose();
        Interlocked.Exchange(ref measurements, 0);

        await shared.GetOrComputeAsync(new InMemoryEnvelopeStore(), Guid.NewGuid().ToString(), _ => ValueTask.FromResult(1));

        Assert.True(Volatile.Read(ref measurements) >= 1);
    }

    [Fact]
    public void OwnedGuard_Dispose_IsIdempotent()
    {
        var g = new StampedeGuard();
        g.Dispose();
        g.Dispose();
    }

    [Fact]
    public async Task DisposeAsync_WaitsForBackgroundRefresh()
    {
        using var f = new GuardFixture();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));
        f.Time.Advance(TimeSpan.FromMinutes(2));

        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stale = await f.Guard.GetOrComputeAsync(f.Store, "k", _ => new ValueTask<string?>(tcs.Task));
        Assert.Equal("v1", stale);

        var d = f.Guard.DisposeAsync().AsTask();
        Assert.False(d.IsCompleted);

        tcs.SetResult("v2");
        await d;

        Assert.Equal(0, f.Guard.PendingBackgroundRefreshes);
        var fresh = new StampedeGuard(
            new StampedeGuardOptions
            {
                DefaultPolicy = new StampedeGuardPolicy
                {
                    SoftTtl = TimeSpan.FromMinutes(1),
                    HardTtl = TimeSpan.FromMinutes(5),
                    EarlyRefresh = null,
                    JitterRatio = 0,
                },
            },
            f.Time);
        var next = await fresh.GetOrComputeAsync(f.Store, "k", _ => ValueTask.FromResult<string?>("unexpected"));
        Assert.Equal("v2", next);
    }

    [Fact]
    public async Task DisposeAsync_GivesUpAfterBudget()
    {
        using var f = new GuardFixture();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));
        f.Time.Advance(TimeSpan.FromMinutes(2));

        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await f.Guard.GetOrComputeAsync(f.Store, "k", _ => new ValueTask<string?>(tcs.Task));

        var d = f.Guard.DisposeAsync().AsTask();
        f.Time.Advance(TimeSpan.FromSeconds(11));

        await d;
    }

    [Fact]
    public async Task ServiceProvider_DisposeAsync_DrainsGuard()
    {
        var services = new ServiceCollection();
        services.AddStampedeGuard();
        var provider = services.BuildServiceProvider();
        _ = provider.GetRequiredService<StampedeGuard>();

        await provider.DisposeAsync();
    }
}
