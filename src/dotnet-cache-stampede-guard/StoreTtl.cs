namespace CacheStampedeGuard;

/// <summary>Limits the lifetimes handed to backing cache stores.</summary>
internal static class StoreTtl
{
    /// <summary>Longest lifetime (3650 days) passed to backing stores; larger values are clamped to it.</summary>
    public static readonly TimeSpan Max = TimeSpan.FromDays(3650);

    /// <summary>Returns <paramref name="ttl"/>, or <see cref="Max"/> when it is greater.</summary>
    public static TimeSpan Clamp(TimeSpan ttl) => ttl > Max ? Max : ttl;
}
