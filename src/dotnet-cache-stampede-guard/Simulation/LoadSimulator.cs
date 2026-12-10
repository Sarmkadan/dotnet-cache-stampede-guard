namespace CacheStampedeGuard.Simulation;

/// <summary>
/// Deterministic discrete-event load simulator: issues requests at a fixed rate against a simulated
/// origin with fixed latency, on a simulated clock, and reports how often the origin was hit.
/// </summary>
public static class LoadSimulator
{
    /// <summary>Runs the simulation described by <paramref name="options"/>.</summary>
    public static async Task<LoadSimulationReport> RunAsync(LoadSimulationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        // Origin completions must run their continuations inline for the run to be deterministic.
        // Inlining is suppressed on threads with a custom SynchronizationContext or TaskScheduler,
        // so the event loop always runs on a plain thread-pool thread.
        return await Task.Run(() => RunCoreAsync(options)).ConfigureAwait(false);
    }

    private static async Task<LoadSimulationReport> RunCoreAsync(LoadSimulationOptions options)
    {

        var clock = new SimulatedTimeProvider();
        var start = clock.GetUtcNow();
        var random = new Random(options.Seed);
        var store = new InMemoryEnvelopeStore(clock);
        var origin = new SimulatedOrigin(clock, options, start);
        using var guard = new StampedeGuard(
            new StampedeGuardOptions { DefaultPolicy = options.Policy, RandomSource = random.NextDouble },
            clock);

        var requests = (int)Math.Floor(options.Duration.TotalSeconds * options.RequestsPerSecond);
        var interval = TimeSpan.FromTicks((long)(TimeSpan.TicksPerSecond / options.RequestsPerSecond));
        var tasks = new List<Task<EntrySource?>>(requests);

        for (var i = 0; i < requests; i++)
        {
            var at = start + (interval * i);
            origin.CompleteUntil(at);
            clock.SetUtcNow(at);
            var key = "key-" + random.Next(options.KeyCount).ToString(System.Globalization.CultureInfo.InvariantCulture);
            tasks.Add(options.Mode == SimulationMode.Guarded
                ? GuardedRequestAsync(guard, store, key, origin, options.Policy)
                : NaiveRequestAsync(store, key, origin, options.Policy));
        }

        origin.CompleteAll();
        await guard.WhenBackgroundIdleAsync().ConfigureAwait(false);
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);

        return new LoadSimulationReport
        {
            TotalRequests = requests,
            OriginCalls = origin.Calls,
            MaxConcurrentOriginCalls = origin.MaxConcurrent,
            CacheHits = results.Count(r => r is EntrySource.Cache or EntrySource.Negative),
            CoalescedWaits = results.Count(r => r == EntrySource.Coalesced),
            StaleServes = results.Count(r => r is EntrySource.StaleWhileRevalidate or EntrySource.StaleOnError),
            EarlyRefreshes = (int)guard.Metrics.EarlyRefreshCount,
            FailedRequests = results.Count(r => r is null),
        };
    }

    private static async Task<EntrySource?> GuardedRequestAsync(
        StampedeGuard guard,
        InMemoryEnvelopeStore store,
        string key,
        SimulatedOrigin origin,
        StampedeGuardPolicy policy)
    {
        try
        {
            var entry = await guard.GetOrComputeEntryAsync(store, key, origin.FetchAsync, policy).ConfigureAwait(false);
            return entry.Source;
        }
        catch (SimulatedOriginException)
        {
            return null;
        }
    }

    private static async Task<EntrySource?> NaiveRequestAsync(
        InMemoryEnvelopeStore store,
        string key,
        SimulatedOrigin origin,
        StampedeGuardPolicy policy)
    {
        if (await store.GetAsync(key, CancellationToken.None).ConfigureAwait(false) is not null)
        {
            return EntrySource.Cache;
        }

        try
        {
            var value = await origin.FetchAsync(CancellationToken.None).ConfigureAwait(false);
            await store.SetAsync(key, BitConverter.GetBytes(value), policy.SoftTtl, CancellationToken.None).ConfigureAwait(false);
            return EntrySource.Origin;
        }
        catch (SimulatedOriginException)
        {
            return null;
        }
    }

    private sealed class SimulatedOrigin
    {
        private readonly PriorityQueue<TaskCompletionSource<long>, (long Ticks, long Seq)> _pending = new();
        private readonly SimulatedTimeProvider _clock;
        private readonly LoadSimulationOptions _options;
        private readonly DateTimeOffset _start;
        private long _seq;
        private int _concurrent;

        public SimulatedOrigin(SimulatedTimeProvider clock, LoadSimulationOptions options, DateTimeOffset start)
        {
            _clock = clock;
            _options = options;
            _start = start;
        }

        public int Calls { get; private set; }

        public int MaxConcurrent { get; private set; }

        public async ValueTask<long> FetchAsync(CancellationToken cancellationToken)
        {
            Calls++;
            _concurrent++;
            MaxConcurrent = Math.Max(MaxConcurrent, _concurrent);
            var startedAt = _clock.GetUtcNow();
            var tcs = new TaskCompletionSource<long>();
            _pending.Enqueue(tcs, ((startedAt + _options.OriginLatency).UtcTicks, _seq++));
            try
            {
                await tcs.Task.ConfigureAwait(false);
            }
            finally
            {
                _concurrent--;
            }

            if (_options.OriginFailsAt?.Invoke(startedAt - _start) == true)
            {
                throw new SimulatedOriginException();
            }

            return startedAt.UtcTicks;
        }

        public void CompleteUntil(DateTimeOffset instant)
        {
            while (_pending.TryPeek(out _, out var due) && due.Ticks <= instant.UtcTicks)
            {
                var tcs = _pending.Dequeue();
                _clock.SetUtcNow(new DateTimeOffset(due.Ticks, TimeSpan.Zero));
                tcs.SetResult(due.Ticks);
            }
        }

        public void CompleteAll()
        {
            while (_pending.TryPeek(out _, out var due))
            {
                CompleteUntil(new DateTimeOffset(due.Ticks, TimeSpan.Zero));
            }
        }
    }

#pragma warning disable CA1032, CA1064 // Private marker exception used only inside the simulator.
    private sealed class SimulatedOriginException : Exception
    {
        public SimulatedOriginException()
            : base("Simulated origin failure.")
        {
        }
    }
#pragma warning restore CA1032, CA1064
}
