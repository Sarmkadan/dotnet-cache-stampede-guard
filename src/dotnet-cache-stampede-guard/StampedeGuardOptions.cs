using System.Text.Json;

namespace CacheStampedeGuard;

/// <summary>
/// Global settings for a <see cref="StampedeGuard"/> instance.
/// </summary>
public sealed class StampedeGuardOptions
{
    /// <summary>Gets or sets the policy used when a call passes no policy.</summary>
    public StampedeGuardPolicy DefaultPolicy { get; set; } = StampedeGuardPolicy.Default;

    /// <summary>Gets or sets the JSON options for envelope serialization.</summary>
    public JsonSerializerOptions? JsonSerializerOptions { get; set; }

    /// <summary>
    /// Gets or sets the source of uniform random numbers in [0, 1) used for XFetch and jitter.
    /// Override with a seeded generator for deterministic tests.
    /// </summary>
    public Func<double>? RandomSource { get; set; }

    /// <summary>Gets or sets an optional prefix applied to every cache key.</summary>
    public string KeyPrefix { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets how far an envelope's <c>ComputedAt</c> may lie after the local clock before the
    /// envelope is treated as a miss and recomputed. Must not be negative; a zero value tolerates no skew.
    /// </summary>
    public TimeSpan MaxClockSkew { get; set; } = TimeSpan.FromSeconds(30);
}
