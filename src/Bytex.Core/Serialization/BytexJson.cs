using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Core.Serialization;

/// <summary>
/// JSON options with converters for engine value types and identifiers.
/// </summary>
public static class BytexJson
{
    public static JsonSerializerOptions Options { get; } = Create();

    public static JsonSerializerOptions Create(bool indented = false)
    {
        JsonSerializerOptions options = new(JsonSerializerDefaults.Web)
        {
            WriteIndented = indented,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: true));
        options.Converters.Add(new PriceConverter());
        options.Converters.Add(new QuantityConverter());
        options.Converters.Add(new MoneyConverter());
        options.Converters.Add(new CurrencyConverter());
        options.Converters.Add(new UnixNanosConverter());
        options.Converters.Add(new CandleSeriesConverter());
        options.Converters.Add(new SamplingRuleConverter());
        options.Converters.Add(new MarketKeyConverter());
        options.Converters.Add(new StringIdentifierConverterFactory());
        return options;
    }

    /// <summary>
    /// The same options, for JSON a PERSON wrote: a member this engine does not know is an error rather than something
    /// to skip over.
    ///
    /// <para>
    /// Ignoring the unknown is right for what a venue sends - an exchange adding a field to its own response must not
    /// stop a running node - and wrong for a configuration file, where an unknown member is a setting somebody believed
    /// they had made. <c>"testnet": true</c> is the case that made this exist: nothing in this engine reads it, so a
    /// node started, said nothing, and traded against the real venue with real money. A refusal naming the member is
    /// the only honest answer, because silence reads as agreement.
    /// </para>
    ///
    /// <para>
    /// Use it where a human hands the engine a file. Never for a wire payload.
    /// </para>
    /// </summary>
    public static JsonSerializerOptions Strict { get; } = CreateStrict();

    /// <summary>A copy of <see cref="Create"/> that refuses unmapped members; see <see cref="Strict"/>.</summary>
    public static JsonSerializerOptions CreateStrict(bool indented = false) =>
        new(Create(indented)) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);

    private static string ReadStringToken(ref Utf8JsonReader reader, string typeName)
    {
        if (reader.TokenType is not (JsonTokenType.String or JsonTokenType.PropertyName))
        {
            throw new JsonException($"Expected a string for {typeName}.");
        }

        return reader.GetString()!;
    }

    private static T ParseToken<T>(string raw, Func<string, T> parse, string typeName)
    {
        try
        {
            return parse(raw);
        }
        catch (Exception e) when (e is FormatException or ArgumentException or OverflowException)
        {
            throw new JsonException($"Invalid {typeName}: '{raw}'.", e);
        }
    }

    private sealed class PriceConverter : JsonConverter<Price>
    {
        public override Price Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Number)
            {
                try
                {
                    return Price.FromDecimal(reader.GetDecimal());
                }
                catch (Exception e) when (e is FormatException or ArgumentException or OverflowException or InvalidOperationException)
                {
                    throw new JsonException("Invalid Price.", e);
                }
            }

            return ParseToken(ReadStringToken(ref reader, nameof(Price)), s => Price.Parse(s), nameof(Price));
        }

        public override void Write(Utf8JsonWriter writer, Price value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }

    private sealed class QuantityConverter : JsonConverter<Quantity>
    {
        public override Quantity Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Number)
            {
                try
                {
                    return Quantity.FromDecimal(reader.GetDecimal());
                }
                catch (Exception e) when (e is FormatException or ArgumentException or OverflowException or InvalidOperationException)
                {
                    throw new JsonException("Invalid Quantity.", e);
                }
            }

            return ParseToken(ReadStringToken(ref reader, nameof(Quantity)), s => Quantity.Parse(s), nameof(Quantity));
        }

        public override void Write(Utf8JsonWriter writer, Quantity value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }

    private sealed class MoneyConverter : JsonConverter<Money>
    {
        public override Money Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            ParseToken(ReadStringToken(ref reader, nameof(Money)), s => Money.Parse(s), nameof(Money));

        public override void Write(Utf8JsonWriter writer, Money value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }

    private sealed class CurrencyConverter : JsonConverter<Currency>
    {
        public override Currency Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            ParseToken(ReadStringToken(ref reader, nameof(Currency)), s => Currency.FromCode(s), nameof(Currency));

        public override void Write(Utf8JsonWriter writer, Currency value, JsonSerializerOptions options) => writer.WriteStringValue(value.Code);

        public override Currency ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            ParseToken(ReadStringToken(ref reader, nameof(Currency)), s => Currency.FromCode(s), nameof(Currency));

        public override void WriteAsPropertyName(Utf8JsonWriter writer, Currency value, JsonSerializerOptions options) =>
            writer.WritePropertyName(value.Code);
    }

    private sealed class UnixNanosConverter : JsonConverter<UnixNanos>
    {
        public override UnixNanos Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Number)
            {
                return reader.TryGetInt64(out long value)
                    ? new UnixNanos(value)
                    : throw new JsonException("Invalid UnixNanos.");
            }

            return ParseToken(ReadStringToken(ref reader, nameof(UnixNanos)), s => UnixNanos.Parse(s), nameof(UnixNanos));
        }

        public override void Write(Utf8JsonWriter writer, UnixNanos value, JsonSerializerOptions options) => writer.WriteNumberValue(value.Value);
    }

    private sealed class CandleSeriesConverter : JsonConverter<CandleSeries>
    {
        public override CandleSeries ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            ParseToken(ReadStringToken(ref reader, nameof(CandleSeries)), s => CandleSeries.Parse(s), nameof(CandleSeries));

        public override void WriteAsPropertyName(Utf8JsonWriter writer, CandleSeries value, JsonSerializerOptions options) =>
            writer.WritePropertyName(value.ToString());

        public override CandleSeries Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            ParseToken(ReadStringToken(ref reader, nameof(CandleSeries)), s => CandleSeries.Parse(s), nameof(CandleSeries));

        public override void Write(Utf8JsonWriter writer, CandleSeries value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }

    private sealed class SamplingRuleConverter : JsonConverter<SamplingRule>
    {
        public override SamplingRule Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            ParseToken(ReadStringToken(ref reader, nameof(SamplingRule)), s => SamplingRule.Parse(s), nameof(SamplingRule));

        public override void Write(Utf8JsonWriter writer, SamplingRule value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }

    private sealed class MarketKeyConverter : JsonConverter<MarketKey>
    {
        public override MarketKey Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            ParseToken(ReadStringToken(ref reader, nameof(MarketKey)), s => MarketKey.Parse(s), nameof(MarketKey));

        public override void Write(Utf8JsonWriter writer, MarketKey value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);

        public override MarketKey ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            ParseToken(ReadStringToken(ref reader, nameof(MarketKey)), s => MarketKey.Parse(s), nameof(MarketKey));

        public override void WriteAsPropertyName(Utf8JsonWriter writer, MarketKey value, JsonSerializerOptions options) =>
            writer.WritePropertyName(value.Value);
    }

    /// <summary>
    /// Handles every identifier struct that wraps a single string (constructor(string) + Value property).
    /// </summary>
    private sealed class StringIdentifierConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) =>
            typeToConvert.IsValueType
            && typeToConvert.Namespace == typeof(Venue).Namespace
            && typeToConvert.GetConstructor([typeof(string)]) is not null
            && typeToConvert.GetProperty("Value")?.PropertyType == typeof(string);

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(StringIdentifierConverter<>).MakeGenericType(typeToConvert))!;
    }

    private sealed class StringIdentifierConverter<T> : JsonConverter<T> where T : struct
    {
        private static readonly ConstructorInfo Ctor = typeof(T).GetConstructor([typeof(string)])!;
        private static readonly PropertyInfo ValueProperty = typeof(T).GetProperty("Value")!;

        private static T ParseIdentifier(ref Utf8JsonReader reader)
        {
            if (reader.TokenType is not (JsonTokenType.String or JsonTokenType.PropertyName))
            {
                throw new JsonException($"Expected a string for {typeof(T).Name}.");
            }

            try
            {
                return (T)Ctor.Invoke([reader.GetString()!]);
            }
            catch (TargetInvocationException e) when (e.InnerException is ArgumentException or FormatException)
            {
                throw new JsonException($"Invalid {typeof(T).Name}.", e.InnerException);
            }
        }

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => ParseIdentifier(ref reader);

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue((string)ValueProperty.GetValue(value)!);

        // Every one of these wraps a single string, so every one of them is a usable property name as well as a
        // usable value. A configuration keyed by a strategy or a venue would otherwise fail the same way an
        // instrument-keyed one did.
        public override T ReadAsPropertyName(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            ParseIdentifier(ref reader);

        public override void WriteAsPropertyName(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
            writer.WritePropertyName((string)ValueProperty.GetValue(value)!);
    }

    public static string FormatDecimal(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}
