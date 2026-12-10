namespace CacheStampedeGuard;

/// <summary>
/// Describes where a value returned by <see cref="StampedeGuard"/> came from.
/// </summary>
public enum EntrySource
{
    /// <summary>A fresh value read from the cache.</summary>
    Cache,

    /// <summary>The value was computed by this caller's origin call.</summary>
    Origin,

    /// <summary>The caller waited for an origin call started by another caller.</summary>
    Coalesced,

    /// <summary>A stale value served while a refresh happens in the background.</summary>
    StaleWhileRevalidate,

    /// <summary>A stale value served because the origin call failed.</summary>
    StaleOnError,

    /// <summary>A cached negative result (the origin previously reported no value).</summary>
    Negative,
}

/// <summary>
/// The result of a guarded lookup: the value plus how fresh it is and where it came from.
/// </summary>
/// <typeparam name="T">The value type.</typeparam>
/// <param name="Value">The value, or <c>default</c> for negative results.</param>
/// <param name="Source">Where the value came from.</param>
/// <param name="Age">Time elapsed since the value was computed.</param>
/// <param name="Error">The origin failure when <see cref="Source"/> is <see cref="EntrySource.StaleOnError"/>.</param>
public sealed record StaleEntry<T>(T? Value, EntrySource Source, TimeSpan Age, Exception? Error = null)
{
    /// <summary>Gets a value indicating whether the value is past its soft TTL.</summary>
    public bool IsStale => Source is EntrySource.StaleWhileRevalidate or EntrySource.StaleOnError;

    /// <summary>Gets a value indicating whether this is a cached absence of value.</summary>
    public bool IsNegative => Source == EntrySource.Negative;
}
