namespace CacheStampedeGuard.Tests;

public class CacheEnvelopeTests
{
    private static readonly DateTimeOffset ComputedAt = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void HardTtlMaxValue_DoesNotOverflow()
    {
        var envelope = new CacheEnvelope<string>("x", ComputedAt, TimeSpan.Zero, TimeSpan.FromMinutes(1), TimeSpan.MaxValue);

        Assert.Equal(DateTimeOffset.MaxValue, envelope.HardExpiresAt);
        Assert.True(envelope.IsUsable(DateTimeOffset.MaxValue.AddDays(-1)));
        Assert.False(envelope.IsFresh(ComputedAt.AddMinutes(2)));
    }

    [Fact]
    public void SoftTtlMaxValue_DoesNotOverflow()
    {
        var envelope = new CacheEnvelope<string>("x", ComputedAt, TimeSpan.Zero, TimeSpan.MaxValue, TimeSpan.MaxValue);

        Assert.True(envelope.IsFresh(ComputedAt.AddYears(100)));
    }

    [Fact]
    public void NormalTtl_Unchanged()
    {
        var envelope = new CacheEnvelope<string>("x", ComputedAt, TimeSpan.Zero, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5));

        Assert.Equal(ComputedAt + TimeSpan.FromMinutes(1), envelope.SoftExpiresAt);
    }
}
