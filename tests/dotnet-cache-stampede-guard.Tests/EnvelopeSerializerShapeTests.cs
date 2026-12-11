using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CacheStampedeGuard.Tests;

public class EnvelopeSerializerShapeTests
{
    private sealed record Product(string Name, decimal Price);

    private static readonly DateTimeOffset ComputedAt = new(2026, 5, 1, 10, 0, 0, TimeSpan.FromHours(2));

    private static CacheEnvelope<T> Env<T>(T value) => new(
        value,
        ComputedAt,
        TimeSpan.FromMilliseconds(321),
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(10));

    private static byte[] Utf8(string json) => Encoding.UTF8.GetBytes(json);

    private static void AssertSixShortNames(JsonElement root)
    {
        Assert.Equal(JsonValueKind.Object, root.ValueKind);
        foreach (var name in new[] { "v", "c", "d", "s", "h", "n" })
        {
            Assert.True(root.TryGetProperty(name, out _), $"missing property '{name}'");
        }
    }

    private static void AssertRoundTrip<T>(T value)
    {
        var serializer = new EnvelopeSerializer();
        var back = serializer.Deserialize<T>(serializer.Serialize(Env(value)));

        Assert.NotNull(back);
        Assert.Equal(value, back.Value);
    }

    [Fact]
    public void WireShape_UsesShortPropertyNames()
    {
        var bytes = new EnvelopeSerializer().Serialize(Env("pinsa"));

        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;

        AssertSixShortNames(root);
        Assert.Equal(new DateTimeOffset(2026, 5, 1, 8, 0, 0, TimeSpan.Zero).UtcTicks, root.GetProperty("c").GetInt64());
        Assert.Equal(3210000L, root.GetProperty("d").GetInt64());
        Assert.Equal(600000000L, root.GetProperty("s").GetInt64());
        Assert.Equal(6000000000L, root.GetProperty("h").GetInt64());
        Assert.False(root.GetProperty("n").GetBoolean());
    }

    [Fact]
    public void ComputedAt_IsNormalizedToUtc()
    {
        var serializer = new EnvelopeSerializer();
        var back = serializer.Deserialize<string>(serializer.Serialize(Env("pinsa")));

        Assert.NotNull(back);
        Assert.Equal(ComputedAt, back.ComputedAt);
        Assert.Equal(TimeSpan.Zero, back.ComputedAt.Offset);
    }

    [Fact]
    public void ShortNames_SurviveCustomNamingPolicy()
    {
        var serializer = new EnvelopeSerializer(new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseUpper,
        });

        var bytes = serializer.Serialize(Env(new Product("pinsa", 12.5m)));

        using var doc = JsonDocument.Parse(bytes);
        AssertSixShortNames(doc.RootElement);
        var value = doc.RootElement.GetProperty("v");
        Assert.True(value.TryGetProperty("NAME", out var name));
        Assert.Equal("pinsa", name.GetString());
        Assert.False(value.TryGetProperty("Name", out _));

        var back = serializer.Deserialize<Product>(bytes);
        Assert.NotNull(back);
        Assert.Equal(new Product("pinsa", 12.5m), back.Value);
    }

    [Fact]
    public void PascalCaseOptions_RoundTripValue()
    {
        var serializer = new EnvelopeSerializer(new JsonSerializerOptions());
        var bytes = serializer.Serialize(Env(new Product("pinsa", 12.5m)));

        using (var doc = JsonDocument.Parse(bytes))
        {
            AssertSixShortNames(doc.RootElement);
            Assert.True(doc.RootElement.GetProperty("v").TryGetProperty("Name", out _));
        }

        var back = serializer.Deserialize<Product>(bytes);
        Assert.NotNull(back);
        Assert.Equal(new Product("pinsa", 12.5m), back.Value);
    }

    [Fact]
    public void EnumConverter_IsHonoured()
    {
        var serializer = new EnvelopeSerializer(new JsonSerializerOptions
        {
            Converters = { new JsonStringEnumConverter() },
        });

        var bytes = serializer.Serialize(Env(DayOfWeek.Friday));

        using (var doc = JsonDocument.Parse(bytes))
        {
            Assert.Equal("Friday", doc.RootElement.GetProperty("v").GetString());
        }

        var back = serializer.Deserialize<DayOfWeek>(bytes);
        Assert.NotNull(back);
        Assert.Equal(DayOfWeek.Friday, back.Value);
    }

    [Fact]
    public void IgnoreDefaultValues_StillRoundTrips()
    {
        var serializer = new EnvelopeSerializer(new JsonSerializerOptions
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        });

        var zeroDuration = new CacheEnvelope<string>(
            "pinsa",
            ComputedAt,
            TimeSpan.Zero,
            TimeSpan.FromMinutes(1),
            TimeSpan.FromMinutes(10),
            IsNegative: false);
        var backPositive = serializer.Deserialize<string>(serializer.Serialize(zeroDuration));

        Assert.NotNull(backPositive);
        Assert.Equal("pinsa", backPositive.Value);
        Assert.Equal(TimeSpan.Zero, backPositive.ComputeDuration);
        Assert.False(backPositive.IsNegative);

        var negative = new CacheEnvelope<string>(
            null,
            ComputedAt,
            TimeSpan.Zero,
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            IsNegative: true);
        var backNegative = serializer.Deserialize<string>(serializer.Serialize(negative));

        Assert.NotNull(backNegative);
        Assert.Null(backNegative.Value);
        Assert.True(backNegative.IsNegative);
    }

    [Fact]
    public void NullOrEmptyPayload_IsMiss()
    {
        var serializer = new EnvelopeSerializer();

        Assert.Null(serializer.Deserialize<int>(null));
        Assert.Null(serializer.Deserialize<int>([]));
    }

    [Fact]
    public void JsonNullLiteral_IsMiss()
    {
        Assert.Null(new EnvelopeSerializer().Deserialize<int>(Utf8("null")));
    }

    [Theory]
    [InlineData("{\"v\":1,\"c\":0,\"d\":0,\"s\":0,\"h\":10}")]
    [InlineData("{\"v\":1,\"c\":0,\"d\":0,\"s\":-1,\"h\":10}")]
    public void ZeroOrNegativeSoftTtl_IsMiss(string payload)
    {
        Assert.Null(new EnvelopeSerializer().Deserialize<int>(Utf8(payload)));
    }

    [Fact]
    public void HardBelowSoft_IsMiss()
    {
        Assert.Null(new EnvelopeSerializer().Deserialize<int>(Utf8("{\"v\":1,\"c\":0,\"d\":0,\"s\":10,\"h\":5}")));
    }

    [Fact]
    public void HardEqualSoft_IsAccepted()
    {
        var back = new EnvelopeSerializer().Deserialize<int>(Utf8("{\"v\":1,\"c\":0,\"d\":0,\"s\":10,\"h\":10}"));

        Assert.NotNull(back);
        Assert.Equal(1, back.Value);
        Assert.Equal(back.SoftTtl, back.HardTtl);
    }

    [Fact]
    public void TypeMismatch_IsMiss()
    {
        var serializer = new EnvelopeSerializer();

        var stringPayload = serializer.Serialize(Env("abc"));
        Assert.Null(serializer.Deserialize<int>(stringPayload));

        var productPayload = serializer.Serialize(Env(new Product("pinsa", 12.5m)));
        Assert.Null(serializer.Deserialize<int>(productPayload));
    }

    [Fact]
    public void TrailingGarbage_IsMiss()
    {
        var serializer = new EnvelopeSerializer();
        var valid = serializer.Serialize(Env(1));
        var withTrailer = valid.Concat(Utf8(" x")).ToArray();

        Assert.NotNull(serializer.Deserialize<int>(valid));
        Assert.Null(serializer.Deserialize<int>(withTrailer));
    }

    [Fact]
    public void UnknownProperties_AreIgnored()
    {
        var back = new EnvelopeSerializer().Deserialize<int>(
            Utf8("{\"v\":1,\"c\":0,\"d\":0,\"s\":10,\"h\":10,\"zz\":123}"));

        Assert.NotNull(back);
        Assert.Equal(1, back.Value);
    }

    [Fact]
    public void PropertyNames_AreMatchedCaseInsensitively_WithWebDefaults()
    {
        var back = new EnvelopeSerializer().Deserialize<int>(
            Utf8("{\"V\":1,\"C\":0,\"D\":0,\"S\":10,\"H\":10,\"N\":true}"));

        Assert.NotNull(back);
        Assert.Equal(1, back.Value);
        Assert.True(back.IsNegative);
    }

    [Fact]
    public void List_RoundTrips()
    {
        AssertRoundTrip(new List<int> { 1, 2, 3 });
    }

    [Fact]
    public void Dictionary_RoundTrips()
    {
        var expected = new Dictionary<string, string> { ["a"] = "1", ["b"] = "two" };
        var serializer = new EnvelopeSerializer();

        var back = serializer.Deserialize<Dictionary<string, string>>(serializer.Serialize(Env(expected)));

        Assert.NotNull(back);
        Assert.NotNull(back.Value);
        Assert.Equal(expected.Count, back.Value.Count);
        foreach (var pair in expected)
        {
            Assert.Equal(pair.Value, back.Value[pair.Key]);
        }
    }

    [Fact]
    public void NestedGenericDictionary_RoundTrips()
    {
        var expected = new Dictionary<string, List<Product>>
        {
            ["shop"] = new() { new Product("pinsa", 12.5m), new Product("focaccia", 4m) },
            ["empty"] = new(),
        };
        var serializer = new EnvelopeSerializer();

        var back = serializer.Deserialize<Dictionary<string, List<Product>>>(serializer.Serialize(Env(expected)));

        Assert.NotNull(back);
        Assert.NotNull(back.Value);
        Assert.Equal(expected.Count, back.Value.Count);
        foreach (var pair in expected)
        {
            Assert.Equal(pair.Value, back.Value[pair.Key]);
        }
    }

    [Fact]
    public void ByteArray_RoundTrips()
    {
        AssertRoundTrip(new byte[] { 0, 255, 7 });
    }

    [Fact]
    public void DateTimeUtc_RoundTrips()
    {
        var value = new DateTime(2026, 5, 1, 8, 0, 0, DateTimeKind.Utc);
        var serializer = new EnvelopeSerializer();

        var back = serializer.Deserialize<DateTime>(serializer.Serialize(Env(value)));

        Assert.NotNull(back);
        Assert.Equal(value, back.Value);
        Assert.Equal(DateTimeKind.Utc, back.Value.Kind);
    }

    [Fact]
    public void Decimal_RoundTrips()
    {
        var serializer = new EnvelopeSerializer();

        var back = serializer.Deserialize<decimal>(serializer.Serialize(Env(12.50m)));

        Assert.NotNull(back);
        Assert.True(12.50m == back.Value);
    }

    [Fact]
    public void LongMaxValue_RoundTrips()
    {
        AssertRoundTrip(long.MaxValue);
    }

    [Fact]
    public void DoubleMaxValue_RoundTrips()
    {
        AssertRoundTrip(double.MaxValue);
    }

    [Fact]
    public void UnicodeAndEscapedString_RoundTrips()
    {
        AssertRoundTrip("пинса 🍕 \"quoted\" \n");
    }

    [Fact]
    public void EmptyString_RoundTripsAsNonNull()
    {
        var serializer = new EnvelopeSerializer();

        var back = serializer.Deserialize<string>(serializer.Serialize(Env(string.Empty)));

        Assert.NotNull(back);
        Assert.Equal(string.Empty, back.Value);
    }

    [Fact]
    public void LargeValue_RoundTrips()
    {
        var value = new string('a', 999_999) + "z";

        AssertRoundTrip(value);
    }

    [Fact]
    public void NullValue_NonNegativeEnvelope_RoundTrips()
    {
        var serializer = new EnvelopeSerializer();

        var back = serializer.Deserialize<string>(serializer.Serialize(Env<string?>(null)));

        Assert.NotNull(back);
        Assert.Null(back.Value);
        Assert.False(back.IsNegative);
    }

    [Fact]
    public void Serialize_Null_Throws()
    {
        var serializer = new EnvelopeSerializer();

        Assert.Throws<ArgumentNullException>(() => serializer.Serialize<int>(null!));
    }

    [Fact]
    public async Task Serializer_IsThreadSafe()
    {
        var serializer = new EnvelopeSerializer();

        var tasks = Enumerable.Range(0, 16).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 1000; i++)
            {
                var input = worker * 1000 + i;
                var back = serializer.Deserialize<int>(serializer.Serialize(Env(input)));

                Assert.NotNull(back);
                Assert.Equal(input, back.Value);
            }
        }));

        await Task.WhenAll(tasks);
    }
}
