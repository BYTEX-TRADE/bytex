using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Bytex.Core.Model;
using Bytex.Core.Serialization;

namespace Bytex.Documents.Schema;

/// <summary>
/// JSON conventions for strategy documents: camelCase, enums as strings, numbers as strings where money or precision
/// is involved - and a member this engine does not model is REFUSED rather than skipped.
///
/// <para>
/// That last part is the rule 0.9.1 set for every configuration, applied here on the owner's ruling of 2026-09-29:
/// strict everywhere. A document is read leniently in most engines as forward compatibility, and what that buys is
/// silence in the one place silence costs most. A misspelled <c>evaluation</c> fell back to the bar close, so the run
/// evaluated on closed bars while the document said it evaluated on ticks - and every figure it produced looked
/// exactly like a figure. The same applies one level up, to a strategy payload's settings: fifteen of them are
/// honoured, so somebody who misspells the sixteenth has every reason to believe it took effect.
/// </para>
///
/// <para>
/// The cost is accepted with open eyes: a document carrying a field a NEWER version of this schema understands is
/// refused by an older engine instead of being read without it. Refusing to run is the answer that can be acted on;
/// running something other than what was written is not.
/// </para>
/// </summary>
public static class DocumentJson
{
    public static JsonSerializerOptions Options { get; } = Create(indented: false);

    public static JsonSerializerOptions IndentedOptions { get; } = Create(indented: true);

    public static JsonSerializerOptions Create(bool indented)
    {
        // Strict, and from BytexJson.CreateStrict rather than by setting the flag here, so a document is read by
        // the same rule as every other configuration this engine accepts.
        JsonSerializerOptions options = BytexJson.CreateStrict(indented);
        options.Converters.Add(new ParamValueJsonConverter());
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
        options.ReadCommentHandling = JsonCommentHandling.Skip;
        options.AllowTrailingCommas = true;
        options.TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { OmitComputedFeeFlags } };
        return options;
    }

    // IsVenue, IsCustom and IsFixed are derived from the mode, and the exported schema does not allow them in a
    // document. They stay known members, so a document an older engine wrote with them is still read.
    private static void OmitComputedFeeFlags(JsonTypeInfo type)
    {
        if (type.Type != typeof(FeeSettings)) { return; }
        foreach (JsonPropertyInfo property in type.Properties.Where(property => property.Set is null))
        {
            property.ShouldSerialize = static (_, _) => false;
        }
    }

    public static string Serialize(StrategyDocument document, bool indented = true) =>
        JsonSerializer.Serialize(document, indented ? IndentedOptions : Options);

    public static StrategyDocument Deserialize(string json) =>
        CheckReferences(JsonSerializer.Deserialize<StrategyDocument>(json, Options));

    public static StrategyDocument Deserialize(JsonElement element) =>
        CheckReferences(element.Deserialize<StrategyDocument>(Options));

    private static StrategyDocument CheckReferences(StrategyDocument? document)
    {
        if (document is null) { throw new JsonException("The document is empty."); }
        foreach (var node in document.Nodes ?? [])
        {
            if (node?.Params is { } settings) { Check(settings); }
        }
        return document;

        static void Check(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in value.EnumerateArray()) { Check(item); }
                return;
            }
            if (value.ValueKind != JsonValueKind.Object) { return; }
            bool reference = value.TryGetProperty("$param", out _);
            foreach (var property in value.EnumerateObject())
            {
                if (reference && !property.NameEquals("$param"))
                {
                    throw new JsonException($"A $param reference cannot include '{property.Name}'.");
                }
                Check(property.Value);
            }
            if (reference && ReadParamValue(value) is null)
            {
                throw new JsonException("Expected a single, nonblank $param reference.");
            }
        }
    }

    internal static bool TryNumber(string? text, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        ReadOnlySpan<char> digits = text.AsSpan(text[0] == '-' ? 1 : 0);
        return !digits.IsEmpty && char.IsAsciiDigit(digits[0]) && char.IsAsciiDigit(digits[^1])
            && decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Reads a numeric parameter value, accepting numbers, numeric strings, or {"$param": name}.</summary>
    public static ParamValue? ReadParamValue(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                return element.TryGetDecimal(out decimal number) ? new ParamValue(number) : null;
            case JsonValueKind.String:
                return TryNumber(element.GetString(), out decimal d) ? new ParamValue(d) : null;
            case JsonValueKind.Object:
                return element.TryGetProperty("$param", out JsonElement p) && p.ValueKind == JsonValueKind.String
                    && element.GetPropertyCount() == 1
                    && !string.IsNullOrWhiteSpace(p.GetString()) ? new ParamValue(p.GetString()!) : null;
            default:
                return null;
        }
    }

    public static string FormatDecimal(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}
