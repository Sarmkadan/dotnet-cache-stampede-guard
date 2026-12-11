using System.Text.Json;
using System.Text.Json.Serialization;

namespace CacheStampedeGuard;

/// <summary>
/// System.Text.Json serialization of <see cref="CacheEnvelope{T}"/>.
/// </summary>
public sealed class EnvelopeSerializer
{
    private readonly JsonSerializerOptions _options;

    /// <summary>Creates a serializer with the given options (web defaults when null).</summary>
    public EnvelopeSerializer(JsonSerializerOptions? options = null)
    {
        _options = options ?? new JsonSerializerOptions(JsonSerializerDefaults.Web);
    }

    /// <summary>Serializes the envelope to UTF-8 JSON.</summary>
    public byte[] Serialize<T>(CacheEnvelope<T> envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        var dto = new Dto<T>
        {
            V = envelope.Value,
            C = envelope.ComputedAt.UtcTicks,
            D = envelope.ComputeDuration.Ticks,
            S = envelope.SoftTtl.Ticks,
            H = envelope.HardTtl.Ticks,
            N = envelope.IsNegative,
        };
        return JsonSerializer.SerializeToUtf8Bytes(dto, _options);
    }

    /// <summary>
    /// Deserializes an envelope; returns <c>null</c> for payloads that are not valid envelopes
    /// (treated as a cache miss instead of failing the request).
    /// </summary>
    public CacheEnvelope<T>? Deserialize<T>(byte[]? payload)
    {
        if (payload is null || payload.Length == 0)
        {
            return null;
        }

        Dto<T>? dto;
        try
        {
            dto = JsonSerializer.Deserialize<Dto<T>>(payload, _options);
        }
        catch (JsonException)
        {
            return null;
        }

        if (dto is null || dto.S <= 0 || dto.H < dto.S)
        {
            return null;
        }

        if (dto.C < DateTimeOffset.MinValue.UtcTicks || dto.C > DateTimeOffset.MaxValue.UtcTicks || dto.D < 0)
        {
            return null;
        }

        return new CacheEnvelope<T>(
            dto.V,
            new DateTimeOffset(dto.C, TimeSpan.Zero),
            TimeSpan.FromTicks(dto.D),
            TimeSpan.FromTicks(dto.S),
            TimeSpan.FromTicks(dto.H),
            dto.N);
    }

    private sealed class Dto<T>
    {
        [JsonPropertyName("v")]
        public T? V { get; set; }

        [JsonPropertyName("c")]
        public long C { get; set; }

        [JsonPropertyName("d")]
        public long D { get; set; }

        [JsonPropertyName("s")]
        public long S { get; set; }

        [JsonPropertyName("h")]
        public long H { get; set; }

        [JsonPropertyName("n")]
        public bool N { get; set; }
    }
}
