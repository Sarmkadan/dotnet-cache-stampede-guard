namespace CacheStampedeGuard.Tests;

// Property-style checks of the XFetch contract. With LookAhead = computeDuration * beta * -ln(u),
// u in (0, 1], a reader refreshes early iff LookAhead >= remaining, so
// P(refresh) = exp(-remaining / (beta * computeDuration)).
// All randomness comes from seeded Random instances so every failure is reproducible.
public class XFetchPolicyPropertyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private const long SoftTtlTicks = 600_000_000; // 60 s
    private static readonly TimeSpan MaxComputeDuration = TimeSpan.FromDays(100000);

    private static CacheEnvelope<int> Envelope(TimeSpan computeDuration)
        => new(1, T0, computeDuration, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120));

    private static double NextUniform(Random random) => 1.0 - random.NextDouble();

    [Theory]
    [InlineData(1, 2, 2, 0.3679)]
    [InlineData(2, 2, 2, 0.6065)]
    [InlineData(1, 2, 6, 0.0498)]
    [InlineData(0.5, 4, 2, 0.3679)]
    [InlineData(1, 10, 1, 0.9048)]
    public void EmpiricalProbability_MatchesExponentialLaw(double beta, double computeSeconds, double remainingSeconds, double expected)
    {
        const int draws = 200_000;
        var random = new Random(12345);
        var policy = new XFetchPolicy(beta);
        var envelope = Envelope(TimeSpan.FromSeconds(computeSeconds));
        var now = T0.AddSeconds(60 - remainingSeconds);

        var hits = 0;
        for (var i = 0; i < draws; i++)
        {
            if (policy.ShouldRefreshEarly(envelope, now, NextUniform(random)))
            {
                hits++;
            }
        }

        var observed = (double)hits / draws;
        Assert.True(
            Math.Abs(observed - expected) <= 0.006,
            $"beta={beta}, computeSeconds={computeSeconds}, remainingSeconds={remainingSeconds}, seed=12345: observed {observed:F4}, expected {expected:F4}");
    }

    [Fact]
    public void MonotonicInTime()
    {
        const int cases = 2000;
        const int instantsPerCase = 10;
        var random = new Random(1);
        var premisesHeld = 0;

        for (var c = 0; c < cases; c++)
        {
            var beta = random.NextDouble() * 5;
            var computeSeconds = random.NextDouble() * 30;
            var u = NextUniform(random);
            var policy = new XFetchPolicy(beta);
            var envelope = Envelope(TimeSpan.FromSeconds(computeSeconds));

            var tTicks = random.NextInt64(0, SoftTtlTicks);
            if (!policy.ShouldRefreshEarly(envelope, T0.AddTicks(tTicks), u))
            {
                continue;
            }

            premisesHeld++;
            for (var k = 0; k < instantsPerCase; k++)
            {
                if (tTicks + 1 >= SoftTtlTicks)
                {
                    break;
                }

                var laterTicks = random.NextInt64(tTicks + 1, SoftTtlTicks);
                if (!policy.ShouldRefreshEarly(envelope, T0.AddTicks(laterTicks), u))
                {
                    Assert.Fail(
                        $"seed=1, case={c}: beta={beta:R}, computeSeconds={computeSeconds:R}, uniform={u:R}, " +
                        $"true at t={tTicks} ticks but false at later t={laterTicks} ticks");
                }
            }
        }

        Assert.True(premisesHeld > 0, "seed=1: no case reached a true refresh decision, so the property was not exercised");
    }

    [Fact]
    public void MonotonicInBeta()
    {
        const int cases = 2000;
        var random = new Random(2);
        var premisesHeld = 0;

        for (var c = 0; c < cases; c++)
        {
            var beta = random.NextDouble() * 5;
            var computeSeconds = random.NextDouble() * 30;
            var u = NextUniform(random);
            var nowTicks = random.NextInt64(0, SoftTtlTicks);
            var now = T0.AddTicks(nowTicks);
            var envelope = Envelope(TimeSpan.FromSeconds(computeSeconds));

            if (!new XFetchPolicy(beta).ShouldRefreshEarly(envelope, now, u))
            {
                continue;
            }

            premisesHeld++;
            if (!new XFetchPolicy(2 * beta).ShouldRefreshEarly(envelope, now, u))
            {
                Assert.Fail(
                    $"seed=2, case={c}: computeSeconds={computeSeconds:R}, uniform={u:R}, nowTicks={nowTicks}: " +
                    $"true with beta={beta:R} but false with beta={2 * beta:R}");
            }
        }

        Assert.True(premisesHeld > 0, "seed=2: no case reached a true refresh decision, so the property was not exercised");
    }

    [Fact]
    public void MonotonicInComputeDuration()
    {
        const int cases = 2000;
        var random = new Random(3);
        var premisesHeld = 0;

        for (var c = 0; c < cases; c++)
        {
            var beta = random.NextDouble() * 5;
            var computeSeconds = random.NextDouble() * 30;
            var u = NextUniform(random);
            var nowTicks = random.NextInt64(0, SoftTtlTicks);
            var now = T0.AddTicks(nowTicks);
            var policy = new XFetchPolicy(beta);

            if (!policy.ShouldRefreshEarly(Envelope(TimeSpan.FromSeconds(computeSeconds)), now, u))
            {
                continue;
            }

            premisesHeld++;
            if (!policy.ShouldRefreshEarly(Envelope(TimeSpan.FromSeconds(2 * computeSeconds)), now, u))
            {
                Assert.Fail(
                    $"seed=3, case={c}: beta={beta:R}, uniform={u:R}, nowTicks={nowTicks}: " +
                    $"true with computeSeconds={computeSeconds:R} but false with computeSeconds={2 * computeSeconds:R}");
            }
        }

        Assert.True(premisesHeld > 0, "seed=3: no case reached a true refresh decision, so the property was not exercised");
    }

    [Fact]
    public void LookAhead_IsNeverNegative_AndNeverThrows()
    {
        const int iterations = 100_000;
        var specialUniforms = new[] { 0.0, 1.0, double.Epsilon, double.NaN, -1.0, 2.0 };
        var random = new Random(7);

        for (var i = 0; i < iterations; i++)
        {
            var pick = random.Next(specialUniforms.Length + 1);
            var u = pick < specialUniforms.Length ? specialUniforms[pick] : NextUniform(random);

            var duration = random.Next(10) switch
            {
                0 => TimeSpan.Zero,
                1 => MaxComputeDuration,
                _ => TimeSpan.FromTicks(random.NextInt64(0, MaxComputeDuration.Ticks + 1)),
            };

            var beta = random.NextDouble() * 1e6;
            var policy = new XFetchPolicy(beta);

            TimeSpan result;
            try
            {
                result = policy.LookAhead(duration, u);
            }
            catch (Exception ex)
            {
                Assert.Fail($"seed=7, iteration={i}: beta={beta:R}, duration={duration}, uniform={u:R} threw {ex.GetType().Name}: {ex.Message}");
                return;
            }

            if (result < TimeSpan.Zero || result > TimeSpan.MaxValue / 2)
            {
                Assert.Fail($"seed=7, iteration={i}: beta={beta:R}, duration={duration}, uniform={u:R} produced out-of-range look-ahead {result}");
            }
        }
    }

    [Fact]
    public void AtOrAfterSoftExpiry_NeverRefreshes()
    {
        // Huge beta and duration make the look-ahead maximal, so only the freshness check can say no.
        var policy = new XFetchPolicy(1e6);
        var envelope = Envelope(TimeSpan.FromDays(1000));
        var uniforms = new[] { 0.0, double.Epsilon, 0.5, 1.0, 2.0, double.NaN, 1e-300 };
        var nows = new[] { T0.AddSeconds(60), T0.AddSeconds(60).AddTicks(1) };

        foreach (var now in nows)
        {
            foreach (var u in uniforms)
            {
                Assert.False(
                    policy.ShouldRefreshEarly(envelope, now, u),
                    $"now={now:O} (SoftExpiresAt={envelope.SoftExpiresAt:O}), uniform={u:R}: refreshed at or after soft expiry");
            }
        }
    }

    [Fact]
    public void ZeroComputeDuration_NeverRefreshesBeforeExpiry()
    {
        // Documents current behaviour: a zero recompute cost gives a zero look-ahead, so a free origin never refreshes early.
        var envelope = Envelope(TimeSpan.Zero);
        var now = T0.AddTicks(SoftTtlTicks - 1); // 59.9999999 s

        Assert.False(XFetchPolicy.Default.ShouldRefreshEarly(envelope, now, double.Epsilon));
    }

    [Fact]
    public void OneTickBeforeExpiry_WithAnyPositiveLookAhead_Refreshes()
    {
        var envelope = Envelope(TimeSpan.FromSeconds(1));
        var now = envelope.SoftExpiresAt.AddTicks(-1);

        Assert.True(XFetchPolicy.Default.ShouldRefreshEarly(envelope, now, 0.5));
    }
}
