using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Floorkeeper.Tool.Data;

/// <summary>The terms every market trades under, from the <c>instruments.csv</c> of an entry or another sheet like it.</summary>
internal static class InstrumentSheet
{
    public const string FileName = "instruments.csv";

    private const string _header = "symbol,market,from,priceStep,sizeStep,marginInit,marginMaint,makerFee,takerFee";

    /// <summary>A sheet with a coin that has left the venue, or with a contract that has no prices of its own, has one more column.</summary>
    private const string _to = ",to", _funding = ",funding";

    public static IReadOnlyList<InstrumentRow> Read(string path)
    {
        string header = File.ReadLines(path).FirstOrDefault() ?? "";
        string last = header == _header + _to ? _to : header == _header + _funding ? _funding : "";
        try
        {
            return [.. CsvFile.Read(path, _header + last).Select(row => Parse(row, last))];
        }
        catch (FormatException error)
        {
            throw new UsageException($"{path}: {error.Message}");
        }
    }

    private static InstrumentRow Parse(string[] row, string last)
    {
        string? extra = row.Length > 9 && row[9].Length > 0 ? row[9] : null;
        InstrumentRow parsed = new()
        {
            Symbol = row[0],
            IsPerp = row[1] switch
            {
                "perp" => true,
                "spot" => false,
                _ => throw new FormatException($"the market is spot or perp, not '{row[1]}'."),
            },
            From = Month(row[2]),
            To = last == _to && extra is not null ? Month(extra) : null,
            Funding = last == _funding && extra is not null ? decimal.Parse(extra, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : null,
            PriceStep = Number(row[3]),
            SizeStep = Number(row[4]),
            MarginInit = Number(row[5]),
            MarginMaint = Number(row[6]),
            MakerFee = Number(row[7]),
            TakerFee = Number(row[8]),
        };
        if (parsed.Funding is not null && !parsed.IsPerp)
        {
            throw new FormatException($"{parsed.Symbol} has a funding rate for the coin, and only a contract has funding.");
        }

        return parsed.Symbol.EndsWith("USDT", StringComparison.Ordinal) && parsed.PriceStep > 0m && parsed.SizeStep > 0m
            ? parsed
            : throw new FormatException($"{parsed.Symbol} must be quoted in USDT and have steps above 0.");
    }

    private static DateOnly Month(string text) => DateOnly.ParseExact(text, "yyyy-MM", CultureInfo.InvariantCulture);

    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
}

internal sealed record InstrumentRow
{
    /// <summary>The name Binance uses for the pair, such as BTCUSDT.</summary>
    public required string Symbol { get; init; }

    public required bool IsPerp { get; init; }

    /// <summary>The first month the tables use: the first whole month in which every market the entry needs has prices.</summary>
    public required DateOnly From { get; init; }

    /// <summary>The last month with prices, if the coin has left the venue.</summary>
    public DateOnly? To { get; init; }

    /// <summary>
    /// The funding rate at 00:00, 08:00 and 16:00 of a contract that Binance publishes no prices for. Such a contract trades at the
    /// prices of the coin, and within its volume. A short pays when the rate is negative.
    /// </summary>
    public decimal? Funding { get; init; }

    public required decimal PriceStep { get; init; }

    public required decimal SizeStep { get; init; }

    public required decimal MarginInit { get; init; }

    public required decimal MarginMaint { get; init; }

    public required decimal MakerFee { get; init; }

    public required decimal TakerFee { get; init; }

    public Instrument ToInstrument()
    {
        InstrumentSpec spec = new()
        {
            Id = MarketKey.Parse($"bx-market:v2/BINANCE/{Symbol}{(IsPerp ? "-PERP" : "")}"),
            RawSymbol = new Symbol(Symbol),
            BaseCurrency = Currency.FromCode(Symbol[..^"USDT".Length]),
            QuoteCurrency = Currency.FromCode("USDT"),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = IsPerp ? InstrumentClass.Swap : InstrumentClass.Spot,
            PricePrecision = PriceStep.Scale,
            SizePrecision = SizeStep.Scale,
            PriceIncrement = new Price(PriceStep, PriceStep.Scale),
            SizeIncrement = new Quantity(SizeStep, SizeStep.Scale),
            MarginInit = MarginInit,
            MarginMaint = MarginMaint,
            MakerFee = MakerFee,
            TakerFee = TakerFee,
        };
        return IsPerp ? new CryptoPerpetual(spec) : new CurrencyPair(spec);
    }
}
