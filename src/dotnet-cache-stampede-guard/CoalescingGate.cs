using System.Collections.Concurrent;

namespace CacheStampedeGuard;

/// <summary>
/// In-process single-flight: concurrent callers for the same key share one execution of the work.
/// </summary>
public sealed class CoalescingGate
{
    private readonly ConcurrentDictionary<string, Task<object?>> _inflight = new(StringComparer.Ordinal);

    /// <summary>Gets the number of keys with work currently in flight.</summary>
    public int InFlightCount => _inflight.Count;

    /// <summary>Returns <c>true</c> when work for <paramref name="key"/> is currently running.</summary>
    public bool IsInFlight(string key) => _inflight.ContainsKey(key);

    /// <summary>
    /// Runs <paramref name="work"/> unless another caller is already running it for the same key,
    /// in which case the existing result is awaited.
    /// </summary>
    /// <returns>The result and whether this caller joined someone else's execution.</returns>
    public async Task<(T Value, bool Coalesced)> RunAsync<T>(
        string key,
        Func<Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(work);

        while (true)
        {
            if (_inflight.TryGetValue(key, out var existing))
            {
                var shared = await existing.WaitAsync(cancellationToken).ConfigureAwait(false);
                return ((T)shared!, true);
            }

            var tcs = new TaskCompletionSource<object?>();
            if (!_inflight.TryAdd(key, tcs.Task))
            {
                continue;
            }

            T value;
            try
            {
                value = await work().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _inflight.TryRemove(new KeyValuePair<string, Task<object?>>(key, tcs.Task));
                if (ex is OperationCanceledException oce)
                {
                    tcs.SetCanceled(oce.CancellationToken);
                }
                else
                {
                    tcs.SetException(ex);
                    _ = tcs.Task.Exception;
                }

                throw;
            }

            _inflight.TryRemove(new KeyValuePair<string, Task<object?>>(key, tcs.Task));
            tcs.SetResult(value);
            return (value, false);
        }
    }
}
