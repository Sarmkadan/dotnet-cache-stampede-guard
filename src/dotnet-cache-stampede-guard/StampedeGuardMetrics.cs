using System.Diagnostics.Metrics;

namespace CacheStampedeGuard;

/// <summary>
/// Counters published on the <c>CacheStampedeGuard</c> meter.
/// </summary>
public sealed class StampedeGuardMetrics : IDisposable
{
    /// <summary>The meter name to subscribe to.</summary>
    public const string MeterName = "CacheStampedeGuard";

    private long _earlyRefreshCount;
    private long _coalescedWaitCount;
    private long _staleServeCount;
    private long _originCallCount;
    private long _negativeHitCount;
    private long _refreshFailureCount;
    private long _storeWriteFailureCount;
    private readonly Meter _meter;
    private readonly bool _ownsMeter;
    private readonly Counter<long> _earlyRefreshes;
    private readonly Counter<long> _coalescedWaits;
    private readonly Counter<long> _staleServes;
    private readonly Counter<long> _originCalls;
    private readonly Counter<long> _negativeHits;
    private readonly Counter<long> _refreshFailures;
    private readonly Counter<long> _storeWriteFailures;

    /// <summary>Creates the counters on a meter from <paramref name="meterFactory"/>, or a private meter.</summary>
    public StampedeGuardMetrics(IMeterFactory? meterFactory = null)
    {
        if (meterFactory is null)
        {
            _meter = new Meter(MeterName);
            _ownsMeter = true;
        }
        else
        {
            _meter = meterFactory.Create(MeterName);
        }

        _earlyRefreshes = _meter.CreateCounter<long>("stampede_guard.early_refreshes", description: "Probabilistic early refreshes started.");
        _coalescedWaits = _meter.CreateCounter<long>("stampede_guard.coalesced_waits", description: "Callers that joined an in-flight origin call.");
        _staleServes = _meter.CreateCounter<long>("stampede_guard.stale_serves", description: "Stale values served (revalidate or error).");
        _originCalls = _meter.CreateCounter<long>("stampede_guard.origin_calls", description: "Origin factory invocations.");
        _negativeHits = _meter.CreateCounter<long>("stampede_guard.negative_hits", description: "Cached negative results served.");
        _refreshFailures = _meter.CreateCounter<long>("stampede_guard.refresh_failures", description: "Background refreshes that failed.");
        _storeWriteFailures = _meter.CreateCounter<long>("stampede_guard.store_write_failures", description: "Envelope writes that failed and were ignored.");
    }

    /// <summary>Gets the number of early refreshes recorded by this instance.</summary>
    public long EarlyRefreshCount => Interlocked.Read(ref _earlyRefreshCount);

    /// <summary>Gets the number of coalesced waits recorded by this instance.</summary>
    public long CoalescedWaitCount => Interlocked.Read(ref _coalescedWaitCount);

    /// <summary>Gets the number of stale serves recorded by this instance.</summary>
    public long StaleServeCount => Interlocked.Read(ref _staleServeCount);

    /// <summary>Gets the number of origin calls recorded by this instance.</summary>
    public long OriginCallCount => Interlocked.Read(ref _originCallCount);

    /// <summary>Gets the number of negative hits recorded by this instance.</summary>
    public long NegativeHitCount => Interlocked.Read(ref _negativeHitCount);

    /// <summary>Gets the number of failed background refreshes recorded by this instance.</summary>
    public long RefreshFailureCount => Interlocked.Read(ref _refreshFailureCount);

    /// <summary>Gets the number of envelope writes that failed and were ignored by this instance.</summary>
    public long StoreWriteFailureCount => Interlocked.Read(ref _storeWriteFailureCount);

    internal void EarlyRefresh()
    {
        Interlocked.Increment(ref _earlyRefreshCount);
        _earlyRefreshes.Add(1);
    }

    internal void CoalescedWait()
    {
        Interlocked.Increment(ref _coalescedWaitCount);
        _coalescedWaits.Add(1);
    }

    internal void StaleServe(string reason)
    {
        Interlocked.Increment(ref _staleServeCount);
        _staleServes.Add(1, new KeyValuePair<string, object?>("reason", reason));
    }

    internal void OriginCall()
    {
        Interlocked.Increment(ref _originCallCount);
        _originCalls.Add(1);
    }

    internal void NegativeHit()
    {
        Interlocked.Increment(ref _negativeHitCount);
        _negativeHits.Add(1);
    }

    internal void RefreshFailure()
    {
        Interlocked.Increment(ref _refreshFailureCount);
        _refreshFailures.Add(1);
    }

    internal void StoreWriteFailure()
    {
        Interlocked.Increment(ref _storeWriteFailureCount);
        _storeWriteFailures.Add(1);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsMeter)
        {
            _meter.Dispose();
        }
    }
}
