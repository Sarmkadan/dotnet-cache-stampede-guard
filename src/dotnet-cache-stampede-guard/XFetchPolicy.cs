namespace CacheStampedeGuard;

/// <summary>
/// Probabilistic early expiration ("XFetch", Vattani et al.): a reader decides to refresh
/// before the soft expiry with a probability that grows as expiry approaches and as the
/// recompute cost grows.
/// </summary>
public sealed class XFetchPolicy
{
    /// <summary>Creates a policy with the given <paramref name="beta"/>.</summary>
    /// <param name="beta">Aggressiveness; 1.0 is the paper's optimum, larger refreshes earlier.</param>
    public XFetchPolicy(double beta = 1.0)
    {
        if (double.IsNaN(beta) || beta < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(beta), beta, "Beta must be a non-negative number.");
        }

        Beta = beta;
    }

    /// <summary>Gets the aggressiveness factor.</summary>
    public double Beta { get; }

    /// <summary>A policy with beta = 1.</summary>
    public static XFetchPolicy Default { get; } = new();

    /// <summary>
    /// Computes how far ahead of now this reader "looks" when deciding to refresh early.
    /// </summary>
    /// <param name="computeDuration">The measured recompute cost.</param>
    /// <param name="uniform">A uniform random number in (0, 1].</param>
    public TimeSpan LookAhead(TimeSpan computeDuration, double uniform)
    {
        if (uniform <= 0 || double.IsNaN(uniform))
        {
            uniform = double.Epsilon;
        }

        if (uniform > 1)
        {
            uniform = 1;
        }

        var seconds = computeDuration.TotalSeconds * Beta * -Math.Log(uniform);
        if (double.IsInfinity(seconds) || seconds > TimeSpan.MaxValue.TotalSeconds / 2)
        {
            return TimeSpan.MaxValue / 2;
        }

        return TimeSpan.FromSeconds(seconds);
    }

    /// <summary>
    /// Decides whether a reader at <paramref name="now"/> should refresh the entry early.
    /// </summary>
    public bool ShouldRefreshEarly<T>(CacheEnvelope<T> envelope, DateTimeOffset now, double uniform)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        if (!envelope.IsFresh(now))
        {
            return false;
        }

        var remaining = envelope.SoftExpiresAt - now;
        return LookAhead(envelope.ComputeDuration, uniform) >= remaining;
    }
}
