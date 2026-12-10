namespace CacheStampedeGuard.Tests;

public class StampedeGuardPolicyTests
{
    [Fact]
    public void Default_IsValid() => StampedeGuardPolicy.Default.Validate();

    [Fact]
    public void HardTtlBelowSoftTtl_Throws()
    {
        var policy = new StampedeGuardPolicy { SoftTtl = TimeSpan.FromMinutes(2), HardTtl = TimeSpan.FromMinutes(1) };
        Assert.Throws<ArgumentOutOfRangeException>(policy.Validate);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.5)]
    [InlineData(double.NaN)]
    public void InvalidJitter_Throws(double jitter)
    {
        Assert.Throws<ArgumentOutOfRangeException>(new StampedeGuardPolicy { JitterRatio = jitter }.Validate);
    }

    [Fact]
    public void NonPositiveNegativeTtl_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(new StampedeGuardPolicy { NegativeTtl = TimeSpan.Zero }.Validate);
    }
}
