namespace CacheStampedeGuard;

/// <summary>
/// In-process single-flight: concurrent callers for the same key share one execution of the work.
/// </summary>
public sealed class CoalescingGate
{
    private readonly object _sync = new();
    private readonly Dictionary<string, Flight> _inflight = new(StringComparer.Ordinal);

    /// <summary>Gets the number of keys with work currently in flight.</summary>
    public int InFlightCount
    {
        get
        {
            lock (_sync)
            {
                return _inflight.Count;
            }
        }
    }

    /// <summary>Returns <c>true</c> when work for <paramref name="key"/> is currently running.</summary>
    public bool IsInFlight(string key)
    {
        lock (_sync)
        {
            return _inflight.ContainsKey(key);
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> unless another caller is already running it for the same key,
    /// in which case the existing result is awaited. The work is not given a cancellation token.
    /// </summary>
    /// <returns>The result and whether this caller joined someone else's execution.</returns>
    public async Task<(T Value, bool Coalesced)> RunAsync<T>(
        string key,
        Func<Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return await RunAsync(key, _ => work(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs <paramref name="work"/> unless another caller is already running it for the same key,
    /// in which case the existing result is awaited.
    /// </summary>
    /// <remarks>
    /// The token passed to <paramref name="work"/> is cancelled only when every caller waiting on the key
    /// has cancelled its own <paramref name="cancellationToken"/>. A caller that cancels stops waiting
    /// with an <see cref="OperationCanceledException"/>; the shared execution continues for the others.
    /// </remarks>
    /// <returns>The result and whether this caller joined someone else's execution.</returns>
    public async Task<(T Value, bool Coalesced)> RunAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(work);

        var (flight, leader) = Join(key);
        if (leader)
        {
            _ = ExecuteAsync(key, flight, work);
        }

        try
        {
            var shared = await flight.Completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return ((T)shared!, !leader);
        }
        finally
        {
            if (!flight.Completion.Task.IsCompleted)
            {
                Abandon(key, flight);
            }
        }
    }

    private (Flight Flight, bool Leader) Join(string key)
    {
        lock (_sync)
        {
            if (_inflight.TryGetValue(key, out var existing))
            {
                existing.Waiters++;
                return (existing, false);
            }

            var created = new Flight { Waiters = 1 };
            _inflight.Add(key, created);
            return (created, true);
        }
    }

    private async Task ExecuteAsync<T>(string key, Flight flight, Func<CancellationToken, Task<T>> work)
    {
        try
        {
            var value = await work(flight.Origin.Token).ConfigureAwait(false);
            Retire(key, flight);
            flight.Completion.TrySetResult(value);
        }
#pragma warning disable CA1031 // The failure is delivered to every waiter through the completion source, not swallowed.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Retire(key, flight);
            if (ex is OperationCanceledException oce)
            {
                flight.Completion.TrySetCanceled(oce.CancellationToken);
            }
            else
            {
                flight.Completion.TrySetException(ex);
                _ = flight.Completion.Task.Exception;
            }
        }
    }

    // Called by a caller that stopped waiting before the work finished. The work is cancelled only when
    // no waiter remains, and the key is released so a later caller starts a fresh execution.
    private void Abandon(string key, Flight flight)
    {
        var cancelOrigin = false;
        lock (_sync)
        {
            flight.Waiters--;
            if (flight.Waiters == 0)
            {
                cancelOrigin = RemoveLocked(key, flight);
            }
        }

        if (cancelOrigin)
        {
            flight.Origin.Cancel();
        }
    }

    private void Retire(string key, Flight flight)
    {
        lock (_sync)
        {
            RemoveLocked(key, flight);
        }
    }

    private bool RemoveLocked(string key, Flight flight)
    {
        if (_inflight.TryGetValue(key, out var current) && ReferenceEquals(current, flight))
        {
            _inflight.Remove(key);
            return true;
        }

        return false;
    }

    private sealed class Flight
    {
        public TaskCompletionSource<object?> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationTokenSource Origin { get; } = new();

        /// <summary>Number of callers still waiting; guarded by the gate's lock.</summary>
        public int Waiters { get; set; }
    }
}
