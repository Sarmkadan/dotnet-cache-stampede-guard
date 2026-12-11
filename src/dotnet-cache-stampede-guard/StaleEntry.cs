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
/// <param name="IsNegative">
/// Whether the result is an absence of value: the origin returned <c>null</c> or matched
/// <see cref="StampedeGuardPolicy.IsNegative"/>, or a cached negative was read. Independent of <see cref="Source"/>,
/// so a negative produced by this caller's origin call has <c>Source</c> <see cref="EntrySource.Origin"/> and <c>IsNegative</c> <c>true</c>.
/// </param>
public sealed record StaleEntry<T>(T? Value, EntrySource Source, TimeSpan Age, Exception? Error = null, bool IsNegative = false)
{
    private TimeSpan _age = Age < TimeSpan.Zero ? TimeSpan.Zero : Age;

    /// <summary>
    /// Gets the time elapsed since the value was computed. A negative age, which happens when the node that wrote the
    /// entry has a clock ahead of this node, is reported as <see cref="TimeSpan.Zero"/>, including through <c>with</c> expressions.
    /// </summary>
    public TimeSpan Age
    {
        get => _age;
        init => _age = value < TimeSpan.Zero ? TimeSpan.Zero : value;
    }

    /// <summary>Gets a value indicating whether the value is past its soft TTL.</summary>
    public bool IsStale => Source is EntrySource.StaleWhileRevalidate or EntrySource.StaleOnError;
}
