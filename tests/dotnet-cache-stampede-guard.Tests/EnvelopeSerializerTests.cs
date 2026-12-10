namespace CacheStampedeGuard.Tests;

public class EnvelopeSerializerTests
{
    private sealed record Product(string Name, decimal Price);

    [Fact]
    public void RoundTrip_PreservesValueAndMetadata()
    {
        var serializer = new EnvelopeSerializer();
        var envelope = new CacheEnvelope<Product>(
            new Product("pinsa", 12.5m),
            new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.FromHours(2)),
            TimeSpan.FromMilliseconds(321),
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(10));

        var back = serializer.Deserialize<Product>(serializer.Serialize(envelope));

        Assert.NotNull(back);
        Assert.Equal(envelope.Value, back.Value);
        Assert.Equal(envelope.ComputedAt, back.ComputedAt);
        Assert.Equal(envelope.ComputeDuration, back.ComputeDuration);
        Assert.Equal(envelope.SoftExpiresAt, back.SoftExpiresAt);
        Assert.Equal(envelope.HardExpiresAt, back.HardExpiresAt);
        Assert.False(back.IsNegative);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"v\":1}")]
    [InlineData("[]")]
    public void Garbage_IsTreatedAsMiss(string payload)
    {
        Assert.Null(new EnvelopeSerializer().Deserialize<int>(System.Text.Encoding.UTF8.GetBytes(payload)));
    }

    [Fact]
    public void NegativeEnvelope_RoundTrips()
    {
        var serializer = new EnvelopeSerializer();
        var envelope = new CacheEnvelope<string>(null, DateTimeOffset.UnixEpoch, TimeSpan.Zero, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), IsNegative: true);
        var back = serializer.Deserialize<string>(serializer.Serialize(envelope));
        Assert.NotNull(back);
        Assert.True(back.IsNegative);
        Assert.Null(back.Value);
    }
}
