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

    [Theory]
    [InlineData("{\"v\":1,\"c\":-1,\"d\":0,\"s\":10,\"h\":10}")]
    [InlineData("{\"v\":1,\"c\":9223372036854775807,\"d\":0,\"s\":10,\"h\":10}")]
    [InlineData("{\"v\":1,\"c\":0,\"d\":-5,\"s\":10,\"h\":10}")]
    public void OutOfRangeMetadata_IsTreatedAsMiss(string payload)
    {
        Assert.Null(new EnvelopeSerializer().Deserialize<int>(System.Text.Encoding.UTF8.GetBytes(payload)));
    }

    [Fact]
    public void MaxComputedAt_IsAccepted()
    {
        var back = new EnvelopeSerializer().Deserialize<int>(
            System.Text.Encoding.UTF8.GetBytes("{\"v\":1,\"c\":3155378975999999999,\"d\":0,\"s\":10,\"h\":10}"));

        Assert.NotNull(back);
        Assert.Equal(DateTimeOffset.MaxValue, back.ComputedAt);
    }

    [Fact]
    public void MutationFuzz_NeverThrows()
    {
        var serializer = new EnvelopeSerializer();
        var seed = serializer.Serialize(new CacheEnvelope<string>(
            "pinsa",
            new DateTimeOffset(2026, 5, 1, 0, 0, 0, TimeSpan.Zero),
            TimeSpan.FromMilliseconds(5),
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(10)));
        var random = new Random(20260101);

        for (var i = 0; i < 20000; i++)
        {
            var payload = (byte[])seed.Clone();
            var mutations = random.Next(1, 4);
            for (var m = 0; m < mutations; m++)
            {
                payload[random.Next(payload.Length)] = (byte)random.Next(256);
            }

            if (random.NextDouble() < 0.1)
            {
                Array.Resize(ref payload, random.Next(payload.Length));
            }

            var result = serializer.Deserialize<string>(payload);
            if (result is not null)
            {
                Assert.True(result.SoftTtl > TimeSpan.Zero);
                Assert.True(result.HardTtl >= result.SoftTtl);
                Assert.True(result.ComputeDuration >= TimeSpan.Zero);
            }
        }
    }

    [Fact]
    public void DigitFuzz_NeverThrows()
    {
        var serializer = new EnvelopeSerializer();
        var random = new Random(20260101);

        for (var i = 0; i < 5000; i++)
        {
            var json = "{\"v\":1,\"c\":" + random.NextInt64(long.MinValue, long.MaxValue)
                + ",\"d\":" + random.NextInt64(long.MinValue, long.MaxValue)
                + ",\"s\":" + random.NextInt64(long.MinValue, long.MaxValue)
                + ",\"h\":" + random.NextInt64(long.MinValue, long.MaxValue) + "}";
            serializer.Deserialize<int>(System.Text.Encoding.UTF8.GetBytes(json));
        }
    }
}
