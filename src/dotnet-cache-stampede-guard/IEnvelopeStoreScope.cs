namespace CacheStampedeGuard;

/// <summary>
/// Implemented by stores that wrap a shared cache. Stores wrapping the same underlying cache must coalesce
/// together in <see cref="StampedeGuard"/>, even when each caller creates its own store instance.
/// </summary>
internal interface IEnvelopeStoreScope
{
    /// <summary>Gets the wrapped cache instance; stores returning the same object share single-flight gates.</summary>
    object Scope { get; }
}
