using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

namespace CacheStampedeGuard;

/// <summary>
/// Coordinates cache reads and origin calls: per-key single-flight, soft/hard TTL,
/// probabilistic early refresh, stale-while-revalidate, serve-stale-on-error, jitter and negative caching.
/// </summary>
public sealed class StampedeGuard : IDisposable, IAsyncDisposable
{
    private static readonly Lazy<StampedeGuard> SharedInstance = new(() => new StampedeGuard(isShared: true));
    private static readonly TimeSpan BackgroundDrainBudget = TimeSpan.FromSeconds(10);

    private readonly ConditionalWeakTable<object, string> _scopeIds = new();
    private readonly ConcurrentDictionary<int, Task> _background = new();
    private readonly StampedeGuardOptions _options;
    private readonly TimeProvider _time;
    private readonly Func<double> _random;
    private readonly EnvelopeSerializer _serializer;
    private readonly bool _ownsMetrics;
    private readonly bool _isShared;
    private int _scopeCounter;
    private int _backgroundCounter;
    private int _disposed;

    /// <summary>Creates a guard.</summary>
    /// <param name="options">Global options; defaults when null.</param>
    /// <param name="timeProvider">Clock; system clock when null.</param>
    /// <param name="metrics">Metrics sink; a private meter when null.</param>
    public StampedeGuard(StampedeGuardOptions? options = null, TimeProvider? timeProvider = null, StampedeGuardMetrics? metrics = null)
    {
        _options = options ?? new StampedeGuardOptions();
        _options.DefaultPolicy.Validate();
        if (_options.MaxClockSkew < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(options), _options.MaxClockSkew, "MaxClockSkew must not be negative.");
        }

        _time = timeProvider ?? TimeProvider.System;
        var source = _options.RandomSource ?? Random.Shared.NextDouble;
        _random = () =>
        {
            var v = source();
            return double.IsNaN(v) || v < 0 ? 0 : v >= 1 ? double.BitDecrement(1.0) : v;
        };
        _serializer = new EnvelopeSerializer(_options.JsonSerializerOptions);
        _ownsMetrics = metrics is null;
        Metrics = metrics ?? new StampedeGuardMetrics();
        Gate = new CoalescingGate();
    }

    private StampedeGuard(bool isShared)
        : this()
    {
        _isShared = isShared;
    }

    /// <summary>Gets a process-wide guard used by the extension methods when no guard is passed.</summary>
    public static StampedeGuard Shared => SharedInstance.Value;

    /// <summary>Gets the single-flight gate.</summary>
    public CoalescingGate Gate { get; }

    /// <summary>Gets the metrics sink.</summary>
    public StampedeGuardMetrics Metrics { get; }

    /// <summary>Gets the number of background refreshes currently running.</summary>
    public int PendingBackgroundRefreshes => _background.Count;

    /// <summary>Returns the value for <paramref name="key"/>, computing it with <paramref name="factory"/> when needed.</summary>
    public async ValueTask<T?> GetOrComputeAsync<T>(
        IEnvelopeStore store,
        string key,
        Func<CancellationToken, ValueTask<T>> factory,
        StampedeGuardPolicy? policy = null,
        CancellationToken cancellationToken = default)
    {
        var entry = await GetOrComputeEntryAsync(store, key, factory, policy, cancellationToken).ConfigureAwait(false);
        return entry.Value;
    }

    /// <summary>Like <see cref="GetOrComputeAsync{T}"/>, but also reports freshness and source.</summary>
    public ValueTask<StaleEntry<T>> GetOrComputeEntryAsync<T>(
        IEnvelopeStore store,
        string key,
        Func<CancellationToken, ValueTask<T>> factory,
        StampedeGuardPolicy? policy = null,
        CancellationToken cancellationToken = default)
        => GetOrComputeEntryAsync((store as IEnvelopeStoreScope)?.Scope ?? store, store, key, factory, policy, cancellationToken);

    internal async ValueTask<StaleEntry<T>> GetOrComputeEntryAsync<T>(
        object scope,
        IEnvelopeStore store,
        string key,
        Func<CancellationToken, ValueTask<T>> factory,
        StampedeGuardPolicy? policy,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(factory);
        policy ??= _options.DefaultPolicy;
        policy.Validate();

        var storeKey = _options.KeyPrefix + key;
        var gateKey = string.Concat(ScopeId(scope), "|", typeof(T).FullName, "|", storeKey);
        var envelope = _serializer.Deserialize<T>(await store.GetAsync(storeKey, cancellationToken).ConfigureAwait(false));
        var now = _time.GetUtcNow();
        if (envelope is not null && envelope.ComputedAt - now > _options.MaxClockSkew)
        {
            envelope = null;
        }

        if (envelope is not null && envelope.IsUsable(now))
        {
            var age = now - envelope.ComputedAt;
            if (envelope.IsNegative)
            {
                Metrics.NegativeHit();
                return new StaleEntry<T>(default, EntrySource.Negative, age, IsNegative: true);
            }

            if (envelope.IsFresh(now))
            {
                if (policy.EarlyRefresh is { } xfetch && xfetch.ShouldRefreshEarly(envelope, now, 1.0 - _random()))
                {
                    if (!Gate.IsInFlight(gateKey))
                    {
                        Metrics.EarlyRefresh();
                        StartBackgroundRefresh(store, storeKey, gateKey, factory, policy);
                    }
                }

                return new StaleEntry<T>(envelope.Value, EntrySource.Cache, age);
            }

            if (policy.StaleWhileRevalidate)
            {
                Metrics.StaleServe("revalidate");
                StartBackgroundRefresh(store, storeKey, gateKey, factory, policy);
                return new StaleEntry<T>(envelope.Value, EntrySource.StaleWhileRevalidate, age);
            }

            try
            {
                return await ComputeAsync(store, storeKey, gateKey, factory, policy, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (policy.ServeStaleOnError && ex is not OperationCanceledException)
            {
                Metrics.StaleServe("error");
                return new StaleEntry<T>(envelope.Value, EntrySource.StaleOnError, _time.GetUtcNow() - envelope.ComputedAt, ex);
            }
        }

        return await ComputeAsync(store, storeKey, gateKey, factory, policy, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Waits until all background refreshes started so far have finished.</summary>
    public async Task WhenBackgroundIdleAsync()
    {
        while (!_background.IsEmpty)
        {
            await Task.WhenAll(_background.Values).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Disposes the metrics owned by this guard. Idempotent, and a no-op for <see cref="Shared"/>, whose metrics stay published
    /// for the life of the process. The guard remains usable afterwards.
    /// </summary>
    public void Dispose()
    {
        if (_isShared || Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_ownsMetrics)
        {
            Metrics.Dispose();
        }
    }

    /// <summary>
    /// Waits up to 10 seconds for background refreshes to finish, then calls <see cref="Dispose"/>.
    /// Refreshes still running after the budget are abandoned, not cancelled.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            await WhenBackgroundIdleAsync().WaitAsync(BackgroundDrainBudget, _time).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Budget exhausted: give up waiting so shutdown is not blocked by a stuck origin call.
        }

        Dispose();
    }

    private async ValueTask<StaleEntry<T>> ComputeAsync<T>(
        IEnvelopeStore store,
        string storeKey,
        string gateKey,
        Func<CancellationToken, ValueTask<T>> factory,
        StampedeGuardPolicy policy,
        CancellationToken cancellationToken)
    {
        var ((envelope, loaded), coalesced) = await Gate.RunAsync(
            gateKey,
            originToken => LoadOrRunOriginAsync(store, storeKey, factory, policy, originToken),
            cancellationToken).ConfigureAwait(false);

        if (coalesced)
        {
            Metrics.CoalescedWait();
        }

        var source = coalesced ? EntrySource.Coalesced : loaded ? EntrySource.Cache : EntrySource.Origin;
        var age = _time.GetUtcNow() - envelope.ComputedAt;
        age = age < TimeSpan.Zero ? TimeSpan.Zero : age;
        if (envelope.IsNegative)
        {
            return new StaleEntry<T>(default, source, age, IsNegative: true);
        }

        return new StaleEntry<T>(envelope.Value, source, age);
    }

    // Runs inside the flight. A caller that missed the store before the previous flight wrote its envelope can
    // join a new flight after that flight has retired; re-reading here returns the envelope instead of
    // calling the origin again. Returns whether the envelope came from the store.
    private async Task<(CacheEnvelope<T> Envelope, bool Loaded)> LoadOrRunOriginAsync<T>(
        IEnvelopeStore store,
        string storeKey,
        Func<CancellationToken, ValueTask<T>> factory,
        StampedeGuardPolicy policy,
        CancellationToken cancellationToken)
    {
        var stored = _serializer.Deserialize<T>(await store.GetAsync(storeKey, cancellationToken).ConfigureAwait(false));
        var now = _time.GetUtcNow();
        if (stored is not null && stored.ComputedAt - now <= _options.MaxClockSkew && stored.IsUsable(now) && stored.IsFresh(now))
        {
            return (stored, true);
        }

        return (await RunOriginAsync(store, storeKey, factory, policy, cancellationToken).ConfigureAwait(false), false);
    }

    private async Task<CacheEnvelope<T>> RunOriginAsync<T>(
        IEnvelopeStore store,
        string storeKey,
        Func<CancellationToken, ValueTask<T>> factory,
        StampedeGuardPolicy policy,
        CancellationToken cancellationToken)
    {
        Metrics.OriginCall();
        var started = _time.GetTimestamp();
        var value = await factory(cancellationToken).ConfigureAwait(false);
        var duration = _time.GetElapsedTime(started);
        var now = _time.GetUtcNow();

        CacheEnvelope<T> envelope;
        if (IsNegativeResult(value, policy))
        {
            envelope = new CacheEnvelope<T>(default, now, duration, policy.NegativeTtl ?? TimeSpan.Zero, policy.NegativeTtl ?? TimeSpan.Zero, IsNegative: true);
            if (policy.NegativeTtl is { } negativeTtl)
            {
                var jittered = Jitter(negativeTtl, policy.JitterRatio);
                envelope = envelope with { SoftTtl = jittered, HardTtl = jittered };
                await TryStoreAsync(store, storeKey, () => _serializer.Serialize(envelope), jittered, cancellationToken).ConfigureAwait(false);
            }

            return envelope;
        }

        var factor = 1.0 + (policy.JitterRatio * _random());
        var soft = Scale(policy.SoftTtl, factor);
        var hard = Scale(policy.HardTtl, factor);
        envelope = new CacheEnvelope<T>(value, now, duration, soft, hard);
        await TryStoreAsync(store, storeKey, () => _serializer.Serialize(envelope), hard, cancellationToken).ConfigureAwait(false);
        return envelope;
    }

    /// <summary>
    /// Writes the envelope on a best-effort basis. A failed write (store error, serialization error) is counted and
    /// ignored so the origin value still reaches the caller and coalesced followers. Cancellation of
    /// <paramref name="cancellationToken"/> still propagates.
    /// </summary>
    private async Task TryStoreAsync(
        IEnvelopeStore store,
        string key,
        Func<byte[]> serialize,
        TimeSpan ttl,
        CancellationToken cancellationToken)
    {
        try
        {
            await store.SetAsync(key, serialize(), ttl, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken == cancellationToken)
        {
            throw;
        }
#pragma warning disable CA1031 // A cache write is an optimisation: a failed write must not fail the read that produced the value.
        catch (Exception)
#pragma warning restore CA1031
        {
            Metrics.StoreWriteFailure();
        }
    }

    private void StartBackgroundRefresh<T>(
        IEnvelopeStore store,
        string storeKey,
        string gateKey,
        Func<CancellationToken, ValueTask<T>> factory,
        StampedeGuardPolicy policy)
    {
        if (Gate.IsInFlight(gateKey))
        {
            return;
        }

        var id = Interlocked.Increment(ref _backgroundCounter);
        var task = RefreshAsync();
        if (!task.IsCompleted)
        {
            _background[id] = task;
            _ = task.ContinueWith(_ => _background.TryRemove(id, out Task? _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        async Task RefreshAsync()
        {
            try
            {
                await Gate.RunAsync(gateKey, () => RunOriginAsync(store, storeKey, factory, policy, CancellationToken.None)).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // A failed background refresh must never surface to the caller that triggered it.
            catch (Exception)
#pragma warning restore CA1031
            {
                Metrics.RefreshFailure();
            }
        }
    }

    private static bool IsNegativeResult<T>(T? value, StampedeGuardPolicy policy)
        => value is null || policy.IsNegative?.Invoke(value) == true;

    private TimeSpan Jitter(TimeSpan ttl, double ratio) => Scale(ttl, 1.0 + (ratio * _random()));

    private static TimeSpan Scale(TimeSpan ttl, double factor)
    {
        var ticks = ttl.Ticks * factor;
        return ticks >= TimeSpan.MaxValue.Ticks ? TimeSpan.MaxValue : TimeSpan.FromTicks((long)ticks);
    }

    private string ScopeId(object scope)
        => _scopeIds.GetValue(scope, _ => Interlocked.Increment(ref _scopeCounter).ToString(System.Globalization.CultureInfo.InvariantCulture));
}
