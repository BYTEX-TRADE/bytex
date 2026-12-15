using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;

namespace Bytex.Core.Migration;

/// <summary>Reads BYTEX v1 identities only for explicit migration; never used by normal v2 parsers.</summary>
public static class LegacyIdentityReader
{
    public static MarketKey ReadMarket(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        int separator = text.LastIndexOf('.');
        if (separator <= 0 || separator == text.Length - 1)
        {
            throw new FormatException("The legacy market identity requires a symbol and venue.");
        }

        string symbol = text[..separator];
        string venue = text[(separator + 1)..];
        if (string.IsNullOrWhiteSpace(symbol) || string.IsNullOrWhiteSpace(venue))
        {
            throw new FormatException("The legacy market identity requires a non-blank symbol and venue.");
        }

        return new MarketKey(new Symbol(symbol), new Venue(venue));
    }

    public static CandleSeries ReadCandle(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        string[] parts = text.Split('-');
        if (parts.Length < 5)
        {
            throw new FormatException("The legacy candle identity is incomplete.");
        }

        int count = parts.Length;
        if (!int.TryParse(parts[count - 4], NumberStyles.None, CultureInfo.InvariantCulture, out int step) || step <= 0)
        {
            throw new FormatException("The legacy sampling rule step is invalid.");
        }

        SamplingMethod aggregation;
        try
        {
            aggregation = SamplingRule.ParseAggregation(parts[count - 3]);
        }
        catch (ArgumentException e)
        {
            throw new FormatException("The legacy sampling aggregation is unknown.", e);
        }

        string priceText = parts[count - 2];
        if (priceText.Length == 0 || char.IsAsciiDigit(priceText[0]) || priceText[0] is '+' or '-'
            || !Enum.TryParse<PriceType>(priceText, true, out PriceType priceType) || !Enum.IsDefined(priceType))
        {
            throw new FormatException("The legacy sampling price type is unknown.");
        }

        SamplingRule rule = new(step, aggregation, priceType);
        CandleOrigin origin = parts[count - 1].ToUpperInvariant() switch
        {
            "EXTERNAL" => CandleOrigin.Provider,
            "INTERNAL" => CandleOrigin.Computed,
            _ => throw new FormatException("The legacy candle origin is unknown."),
        };
        if (rule.Step <= 0 || !Enum.IsDefined(rule.Aggregation) || !Enum.IsDefined(rule.PriceType))
        {
            throw new FormatException("The legacy sampling rule is invalid.");
        }

        return new CandleSeries(ReadMarket(string.Join('-', parts.Take(count - 4))), rule, origin);
    }
}
