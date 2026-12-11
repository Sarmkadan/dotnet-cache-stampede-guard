using CacheStampedeGuard.Simulation;

namespace CacheStampedeGuard.Tests;

public class LoadSimulatorTests
{
    private static LoadSimulationOptions Base => new()
    {
        Duration = TimeSpan.FromMinutes(5),
        RequestsPerSecond = 50,
        OriginLatency = TimeSpan.FromSeconds(2),
        KeyCount = 1,
        Policy = new StampedeGuardPolicy
        {
            SoftTtl = TimeSpan.FromSeconds(30),
            HardTtl = TimeSpan.FromMinutes(2),
            JitterRatio = 0,
        },
    };

    [Fact]
    public async Task SameSeed_ProducesIdenticalReports()
    {
        var a = await LoadSimulator.RunAsync(Base);
        var b = await LoadSimulator.RunAsync(Base);
        Assert.Equal(a, b);
        Assert.Equal(15000, a.TotalRequests);
    }

    [Fact]
    public async Task Guarded_HitsOriginFarLessThanNaive()
    {
        var naive = await LoadSimulator.RunAsync(Base with { Mode = SimulationMode.NaiveCacheAside });
        var guarded = await LoadSimulator.RunAsync(Base);

        Assert.True(naive.MaxConcurrentOriginCalls >= 100, $"naive max concurrency {naive.MaxConcurrentOriginCalls}");
        Assert.Equal(1, guarded.MaxConcurrentOriginCalls);
        Assert.True(guarded.OriginCalls * 20 < naive.OriginCalls, $"guarded {guarded.OriginCalls} vs naive {naive.OriginCalls}");
    }

    [Fact]
    public async Task Guarded_WithSwr_OnlyColdStartWaits()
    {
        var report = await LoadSimulator.RunAsync(Base);
        Assert.Equal(99, report.CoalescedWaits);
        Assert.Equal(0, report.FailedRequests);
        Assert.True(report.HitRatio > 0.99);
    }

    [Fact]
    public async Task XFetch_RefreshesEarly_SoFewerStaleServes()
    {
        var withoutXFetch = await LoadSimulator.RunAsync(Base with { Policy = Base.Policy with { EarlyRefresh = null } });
        var withXFetch = await LoadSimulator.RunAsync(Base with { Policy = Base.Policy with { EarlyRefresh = new XFetchPolicy(1.0) } });

        Assert.True(withXFetch.EarlyRefreshes > 0);
        Assert.Equal(0, withoutXFetch.EarlyRefreshes);
        Assert.True(withXFetch.StaleServes < withoutXFetch.StaleServes, $"{withXFetch.StaleServes} vs {withoutXFetch.StaleServes}");
    }

    [Fact]
    public async Task OriginOutage_IsBridgedByStaleOnError()
    {
        var options = Base with
        {
            Policy = Base.Policy with { StaleWhileRevalidate = false, EarlyRefresh = null },
            OriginFailsAt = elapsed => elapsed > TimeSpan.FromSeconds(20) && elapsed < TimeSpan.FromSeconds(90),
        };

        var report = await LoadSimulator.RunAsync(options);

        Assert.Equal(0, report.FailedRequests);
        Assert.True(report.StaleServes > 0);
    }

    [Fact]
    public async Task InvalidOptions_Throw()
    {
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => LoadSimulator.RunAsync(Base with { RequestsPerSecond = 0 }));
    }

    [Theory]
    [InlineData(0d)]
    [InlineData(-1d)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(1_000_001d)]
    [InlineData(1e8)]
    public void InvalidRate_Throws(double requestsPerSecond)
    {
        var options = Base with { RequestsPerSecond = requestsPerSecond };

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => options.Validate());
        Assert.Equal("RequestsPerSecond", ex.ParamName);
    }

    [Fact]
    public async Task TooManyRequests_ThrowsBeforeAllocating()
    {
        var options = Base with { Duration = TimeSpan.FromDays(1), RequestsPerSecond = 1_000_000 };

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => options.Validate());
        Assert.Equal("Duration", ex.ParamName);
        Assert.Contains("50,000,000", ex.Message, StringComparison.Ordinal);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => LoadSimulator.RunAsync(options));
    }

    [Fact]
    public void AtTheLimit_IsAccepted()
    {
        var options = Base with { Duration = TimeSpan.FromSeconds(50), RequestsPerSecond = 1_000_000 };

        options.Validate();
        Assert.Equal(50_000_000, options.TotalRequests);
    }

    [Fact]
    public async Task TotalRequests_MatchesReport()
    {
        var report = await LoadSimulator.RunAsync(Base);

        Assert.Equal(15000, Base.TotalRequests);
        Assert.Equal(Base.TotalRequests, report.TotalRequests);
    }

    [Theory]
    [InlineData("Duration")]
    [InlineData("OriginLatency")]
    [InlineData("KeyCount")]
    public void OtherInvalidOptions_Throw(string paramName)
    {
        var options = paramName switch
        {
            "Duration" => Base with { Duration = TimeSpan.Zero },
            "OriginLatency" => Base with { OriginLatency = TimeSpan.FromMilliseconds(-1) },
            _ => Base with { KeyCount = 0 },
        };

        var ex = Assert.Throws<ArgumentOutOfRangeException>(() => options.Validate());
        Assert.Equal(paramName, ex.ParamName);
    }
}
