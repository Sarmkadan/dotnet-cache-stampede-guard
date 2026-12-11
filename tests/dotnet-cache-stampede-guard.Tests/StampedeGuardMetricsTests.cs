using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;

namespace CacheStampedeGuard.Tests;

public class StampedeGuardMetricsTests
{
    private static readonly string[] AllInstruments =
    [
        "stampede_guard.coalesced_waits",
        "stampede_guard.early_refreshes",
        "stampede_guard.negative_hits",
        "stampede_guard.origin_calls",
        "stampede_guard.refresh_failures",
        "stampede_guard.stale_serves",
        "stampede_guard.store_write_failures",
    ];

    [Fact]
    public async Task EarlyRefresh_RecordsEarlyRefreshAndBackgroundOrigin()
    {
        using var rec = new MeterRecorder();
        using var f = new GuardFixture(Policy(earlyRefresh: new XFetchPolicy(1.0)));
        // Origin takes 10 s on the fake clock. With uniform = 0.01, XFetch looks ahead 46 s, which passes the
        // 10 s left before soft expiry at t = 60 s.
        f.Random.Value = 0.99;
        await f.Guard.GetOrComputeAsync(f.Store, "k", _ =>
        {
            f.Time.Advance(TimeSpan.FromSeconds(10));
            return ValueTask.FromResult<string?>("v1");
        });
        f.Time.Advance(TimeSpan.FromSeconds(50));

        var entry = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", _ => ValueTask.FromResult<string?>("v2"));
        await f.Guard.WhenBackgroundIdleAsync();

        Assert.Equal(EntrySource.Cache, entry.Source);
        Assert.Equal("v1", entry.Value);
        Assert.Equal(Counts(("stampede_guard.early_refreshes", 1), ("stampede_guard.origin_calls", 2)), rec.Totals());
    }

    [Fact]
    public async Task CoalescedWait_RecordsOneWaitAndOneOriginCall()
    {
        using var rec = new MeterRecorder();
        using var f = new GuardFixture();
        var release = new TaskCompletionSource<string?>();

        var leader = f.Guard.GetOrComputeEntryAsync(f.Store, "k", _ => new ValueTask<string?>(release.Task)).AsTask();
        var follower = f.Guard.GetOrComputeEntryAsync(f.Store, "k", _ => ValueTask.FromResult<string?>("unexpected")).AsTask();
        release.SetResult("v");
        await Task.WhenAll(leader, follower);

        Assert.Equal(EntrySource.Coalesced, (await follower).Source);
        Assert.Equal(Counts(("stampede_guard.coalesced_waits", 1), ("stampede_guard.origin_calls", 1)), rec.Totals());
    }

    [Fact]
    public async Task StaleWhileRevalidate_RecordsRevalidateServeAndBackgroundOrigin()
    {
        using var rec = new MeterRecorder();
        using var f = new GuardFixture();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));
        f.Time.Advance(TimeSpan.FromMinutes(2));

        var entry = await f.Guard.GetOrComputeEntryAsync(f.Store, "k", f.Counting("v2"));
        await f.Guard.WhenBackgroundIdleAsync();

        Assert.Equal(EntrySource.StaleWhileRevalidate, entry.Source);
        Assert.Equal(Counts(("stampede_guard.origin_calls", 2), ("stampede_guard.stale_serves", 1)), rec.Totals());
        Assert.Equal(new string?[] { "revalidate" }, rec.Reasons("stampede_guard.stale_serves"));
    }

    [Fact]
    public async Task StaleOnError_RecordsErrorServeAndFailedOriginCall()
    {
        using var rec = new MeterRecorder();
        using var f = new GuardFixture(Policy(staleWhileRevalidate: false));
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));
        f.Time.Advance(TimeSpan.FromMinutes(2));

        var entry = await f.Guard.GetOrComputeEntryAsync<string?>(
            f.Store, "k", _ => throw new TimeoutException("db down"));

        Assert.Equal(EntrySource.StaleOnError, entry.Source);
        Assert.Equal(Counts(("stampede_guard.origin_calls", 2), ("stampede_guard.stale_serves", 1)), rec.Totals());
        Assert.Equal(new string?[] { "error" }, rec.Reasons("stampede_guard.stale_serves"));
    }

    [Fact]
    public async Task NegativeHit_RecordsNegativeHitWithoutSecondOriginCall()
    {
        using var rec = new MeterRecorder();
        using var f = new GuardFixture(Policy(negativeTtl: TimeSpan.FromSeconds(10)));
        await f.Guard.GetOrComputeEntryAsync<string?>(f.Store, "missing", _ => ValueTask.FromResult<string?>(null));

        var entry = await f.Guard.GetOrComputeEntryAsync<string?>(f.Store, "missing", _ => ValueTask.FromResult<string?>("unexpected"));

        Assert.Equal(EntrySource.Negative, entry.Source);
        Assert.Equal(Counts(("stampede_guard.negative_hits", 1), ("stampede_guard.origin_calls", 1)), rec.Totals());
    }

    [Fact]
    public async Task BackgroundRefreshFailure_RecordsRevalidateServeAndRefreshFailure()
    {
        using var rec = new MeterRecorder();
        using var f = new GuardFixture();
        await f.Guard.GetOrComputeAsync(f.Store, "k", f.Counting("v1"));
        f.Time.Advance(TimeSpan.FromMinutes(2));

        var entry = await f.Guard.GetOrComputeEntryAsync<string?>(f.Store, "k", _ => throw new InvalidOperationException("origin down"));
        await f.Guard.WhenBackgroundIdleAsync();

        Assert.Equal("v1", entry.Value);
        Assert.Equal(
            Counts(("stampede_guard.origin_calls", 2), ("stampede_guard.refresh_failures", 1), ("stampede_guard.stale_serves", 1)),
            rec.Totals());
        Assert.Equal(new string?[] { "revalidate" }, rec.Reasons("stampede_guard.stale_serves"));
    }

    [Fact]
    public void AddStampedeGuard_WithAddMetrics_CreatesInstrumentsOnFactoryMeter()
    {
        using var rec = new MeterRecorder();
        var services = new ServiceCollection();
        services.AddMetrics();
        services.AddStampedeGuard();
        using var provider = services.BuildServiceProvider();

        var metrics = provider.GetRequiredService<StampedeGuardMetrics>();

        Assert.Equal(AllInstruments, rec.Published());
        // Metrics dispose only meters they created themselves; a factory-created meter stays with the factory.
        metrics.Dispose();
        Assert.Empty(rec.Completed());
    }

    [Fact]
    public void ServiceProvider_Dispose_DisposesFactoryMeter()
    {
        using var rec = new MeterRecorder();
        var services = new ServiceCollection();
        services.AddMetrics();
        services.AddStampedeGuard();
        var provider = services.BuildServiceProvider();
        provider.GetRequiredService<StampedeGuardMetrics>();
        Assert.Equal(AllInstruments, rec.Published());

        provider.Dispose();

        Assert.Equal(AllInstruments, rec.Completed());
    }

    private static StampedeGuardPolicy Policy(
        XFetchPolicy? earlyRefresh = null,
        bool staleWhileRevalidate = true,
        TimeSpan? negativeTtl = null) => new()
    {
        SoftTtl = TimeSpan.FromMinutes(1),
        HardTtl = TimeSpan.FromMinutes(5),
        EarlyRefresh = earlyRefresh,
        StaleWhileRevalidate = staleWhileRevalidate,
        NegativeTtl = negativeTtl,
        JitterRatio = 0,
    };

    private static SortedDictionary<string, int> Counts(params (string Name, int Count)[] expected)
    {
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (name, count) in expected)
        {
            counts[name] = count;
        }

        return counts;
    }

    /// <summary>
    /// Listens to <see cref="StampedeGuardMetrics.MeterName"/> and records every measurement. Only instruments published
    /// after the listener starts, on the constructing thread, are enabled: meters from other tests running in parallel are
    /// ignored. Create the recorder before the guard or provider under test, in the same synchronous code path.
    /// </summary>
    private sealed class MeterRecorder : IDisposable
    {
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private readonly object _sync = new();
        private readonly MeterListener _listener = new();
        private readonly List<string> _published = [];
        private readonly List<string> _completed = [];
        private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string?>> _reasons = new(StringComparer.Ordinal);
        // Start() replays InstrumentPublished for every existing instrument on this thread; those belong to other tests.
        private readonly bool _started;

        public MeterRecorder()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (!_started || instrument.Meter.Name != StampedeGuardMetrics.MeterName || Environment.CurrentManagedThreadId != _threadId)
                {
                    return;
                }

                lock (_sync)
                {
                    _published.Add(instrument.Name);
                }

                listener.EnableMeasurementEvents(instrument);
            };
            _listener.MeasurementsCompleted = (instrument, _) =>
            {
                lock (_sync)
                {
                    _completed.Add(instrument.Name);
                }
            };
            _listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) =>
            {
                string? reason = null;
                foreach (var tag in tags)
                {
                    if (tag.Key == "reason")
                    {
                        reason = tag.Value as string;
                    }
                }

                lock (_sync)
                {
                    _counts[instrument.Name] = _counts.GetValueOrDefault(instrument.Name) + 1;
                    if (!_reasons.TryGetValue(instrument.Name, out var list))
                    {
                        _reasons[instrument.Name] = list = [];
                    }

                    list.Add(reason);
                }
            });
            _listener.Start();
            _started = true;
        }

        public SortedDictionary<string, int> Totals()
        {
            lock (_sync)
            {
                return new SortedDictionary<string, int>(_counts, StringComparer.Ordinal);
            }
        }

        public string[] Published()
        {
            lock (_sync)
            {
                return _published.Order(StringComparer.Ordinal).ToArray();
            }
        }

        public string[] Completed()
        {
            lock (_sync)
            {
                return _completed.Order(StringComparer.Ordinal).ToArray();
            }
        }

        public string?[] Reasons(string instrumentName)
        {
            lock (_sync)
            {
                return _reasons.TryGetValue(instrumentName, out var list) ? list.ToArray() : [];
            }
        }

        public void Dispose() => _listener.Dispose();
    }
}
