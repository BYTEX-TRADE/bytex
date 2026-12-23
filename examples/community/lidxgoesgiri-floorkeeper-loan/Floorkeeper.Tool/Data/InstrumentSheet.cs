using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Floorkeeper.Tool.Data;

/// <summary>The terms every market trades under, from the <c>instruments.csv</c> of an entry.</summary>
internal static class InstrumentSheet
{
    public const string FileName = "instruments.csv";

    private const string _header = "symbol,market,from,priceStep,sizeStep,marginInit,marginMaint,makerFee,takerFee";

    public static IReadOnlyList<InstrumentRow> Read(string folder)
    {
        string path = $"{folder}/{FileName}";
        try
        {
            return [.. CsvFile.Read(path, _header).Select(Parse)];
        }
        catch (FormatException error)
        {
            throw new UsageException($"{path}: {error.Message}");
        }
    }

    private static InstrumentRow Parse(string[] row)
    {
        InstrumentRow parsed = new()
        {
            Symbol = row[0],
            IsPerp = row[1] switch
            {
                "perp" => true,
                "spot" => false,
                _ => throw new FormatException($"the market is spot or perp, not '{row[1]}'."),
            },
            From = DateOnly.ParseExact(row[2], "yyyy-MM", CultureInfo.InvariantCulture),
            PriceStep = Number(row[3]),
            SizeStep = Number(row[4]),
            MarginInit = Number(row[5]),
            MarginMaint = Number(row[6]),
            MakerFee = Number(row[7]),
            TakerFee = Number(row[8]),
        };
        return parsed.Symbol.EndsWith("USDT", StringComparison.Ordinal) && parsed.PriceStep > 0m && parsed.SizeStep > 0m
            ? parsed
            : throw new FormatException($"{parsed.Symbol} must be quoted in USDT and have steps above 0.");
    }

    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
}

internal sealed record InstrumentRow
{
    /// <summary>The name Binance uses for the pair, such as BTCUSDT.</summary>
    public required string Symbol { get; init; }

    public required bool IsPerp { get; init; }

    /// <summary>The first month the tables use: the first whole month in which every market the entry needs has prices.</summary>
    public required DateOnly From { get; init; }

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
