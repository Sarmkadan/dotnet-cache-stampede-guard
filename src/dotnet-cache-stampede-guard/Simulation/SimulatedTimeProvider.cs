namespace CacheStampedeGuard.Simulation;

/// <summary>
/// A manually advanced clock. Timestamps are in ticks so elapsed time is exact.
/// </summary>
public sealed class SimulatedTimeProvider : TimeProvider
{
    private long _utcTicks;

    /// <summary>Creates a clock starting at <paramref name="start"/> (2026-01-01 UTC when null).</summary>
    public SimulatedTimeProvider(DateTimeOffset? start = null)
    {
        _utcTicks = (start ?? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)).UtcTicks;
    }

    /// <inheritdoc />
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

    /// <inheritdoc />
    public override long GetTimestamp() => Interlocked.Read(ref _utcTicks);

    /// <summary>Moves the clock forward by <paramref name="delta"/>.</summary>
    public void Advance(TimeSpan delta)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delta, TimeSpan.Zero);
        Interlocked.Add(ref _utcTicks, delta.Ticks);
    }

    /// <summary>Moves the clock to <paramref name="instant"/>; moving backwards is not allowed.</summary>
    public void SetUtcNow(DateTimeOffset instant)
    {
        var ticks = instant.UtcTicks;
        if (ticks < Interlocked.Read(ref _utcTicks))
        {
            throw new ArgumentOutOfRangeException(nameof(instant), instant, "The simulated clock cannot move backwards.");
        }

        Interlocked.Exchange(ref _utcTicks, ticks);
    }
}
