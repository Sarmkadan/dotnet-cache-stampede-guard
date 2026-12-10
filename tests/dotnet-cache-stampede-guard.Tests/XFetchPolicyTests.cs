namespace CacheStampedeGuard.Tests;

public class XFetchPolicyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static CacheEnvelope<int> Envelope(TimeSpan computeDuration)
        => new(1, T0, computeDuration, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120));

    [Fact]
    public void LookAhead_ScalesWithComputeDurationAndBeta()
    {
        var u = Math.Exp(-1);
        Assert.Equal(2.0, new XFetchPolicy(1).LookAhead(TimeSpan.FromSeconds(2), u).TotalSeconds, 6);
        Assert.Equal(6.0, new XFetchPolicy(3).LookAhead(TimeSpan.FromSeconds(2), u).TotalSeconds, 6);
    }

    [Fact]
    public void ShouldRefreshEarly_FarFromExpiry_IsFalse()
    {
        Assert.False(XFetchPolicy.Default.ShouldRefreshEarly(Envelope(TimeSpan.FromSeconds(1)), T0.AddSeconds(10), 0.5));
    }

    [Fact]
    public void ShouldRefreshEarly_CloseToExpiryWithExpensiveCompute_IsTrue()
    {
        Assert.True(XFetchPolicy.Default.ShouldRefreshEarly(Envelope(TimeSpan.FromSeconds(5)), T0.AddSeconds(58), 0.5));
    }

    [Fact]
    public void ShouldRefreshEarly_ZeroBeta_NeverRefreshes()
    {
        Assert.False(new XFetchPolicy(0).ShouldRefreshEarly(Envelope(TimeSpan.FromSeconds(30)), T0.AddSeconds(59), 1e-9));
    }

    [Fact]
    public void ShouldRefreshEarly_AfterSoftExpiry_IsFalse()
    {
        Assert.False(XFetchPolicy.Default.ShouldRefreshEarly(Envelope(TimeSpan.FromSeconds(30)), T0.AddSeconds(61), 0.01));
    }

    [Fact]
    public void LookAhead_ZeroRandom_DoesNotOverflow()
    {
        var ahead = XFetchPolicy.Default.LookAhead(TimeSpan.FromDays(1000), 0);
        Assert.True(ahead > TimeSpan.Zero);
    }

    [Fact]
    public void Constructor_RejectsNegativeBeta()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new XFetchPolicy(-0.1));
    }
}
