using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Floorkeeper.Tests;

/// <summary>
/// A made-up BTC spot and perpetual market in a temporary folder, stored in the archive format the Engine reads.
/// </summary>
internal sealed class SyntheticMarket : IDisposable
{
    public const string SpotBars = "bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider";
    public const string PerpBars = "bx-candle:v2/BINANCE/BTCUSDT-PERP/hour/1/last/provider";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("floorkeeper-test-");

    /// <summary>Forward slashes, so the path can go into a JSON file as it is.</summary>
    public string Root => _root.FullName.Replace('\\', '/');

    public string Archive => $"{Root}/{ArchiveName}";

    public string ArchiveName { get; init; } = "archive";

    public string Reports => $"{Root}/reports";

    /// <summary>The BTC traded in every bar. The Engine lets a run take a tenth of it.</summary>
    public decimal Volume { get; init; } = 1_000m;

    /// <summary>The share of its value a new perpetual position has to post.</summary>
    public decimal PerpMarginInit { get; init; } = 0.01m;

    /// <summary>The smallest order in dollars that the spot market takes, if it has such a limit.</summary>
    public decimal? SmallestOrder { get; init; }

    /// <summary>The smallest order in BTC that the spot market takes, if it has such a limit.</summary>
    public decimal? SmallestQuantity { get; init; }

    /// <summary>What a long perpetual position pays a short one, by time; negative when the short pays.</summary>
    public IReadOnlyList<(string Time, decimal Rate)> Funding { get; init; } = [];

    /// <summary>The bars in which the price fell below the close for a moment, by close time.</summary>
    public IReadOnlyList<(string Time, decimal Low)> Dips { get; init; } = [];

    /// <summary>The close times of the bars the perpetual market does not have.</summary>
    public IReadOnlyList<string> MissingPerpBars { get; init; } = [];

    /// <summary>Writes one bar per hour in both markets, flat but for the dips; the first bar closes at <paramref name="firstClose"/>.</summary>
    public async Task WriteAsync(string firstClose, params decimal[] closes)
    {
        MarketArchive archive = new(Archive);
        await archive.WriteInstrumentsAsync([Spot(), Perp()]);
        UnixNanos first = UnixNanos.Parse(firstClose);
        List<Bar> perpBars = [.. closes.Select((close, hour) => Flat(PerpBars, close, first.AddNanos(hour * UnixNanos.NanosPerHour)))];
        await archive.WriteBarsAsync(perpBars.Select(bar => bar with { CandleSeries = CandleSeries.Parse(SpotBars) }));
        await archive.WriteBarsAsync(perpBars.Where(bar => !MissingPerpBars.Select(UnixNanos.Parse).Contains(bar.EventTime)));
        await archive.WriteFundingRatesAsync(Funding.Select(row =>
            new FundingRateUpdate(Perp().Id, row.Rate, null, UnixNanos.Parse(row.Time), UnixNanos.Parse(row.Time))));
    }

    public void Dispose() => _root.Delete(recursive: true);

    private Bar Flat(string series, decimal close, UnixNanos closeTime)
    {
        Price price = new(close, 2);
        Price low = new(Dips.Where(dip => UnixNanos.Parse(dip.Time) == closeTime).Select(dip => dip.Low).Append(close).First(), 2);
        return new Bar(CandleSeries.Parse(series), price, price, low, price, new Quantity(Volume, 3), closeTime, closeTime);
    }

    private CurrencyPair Spot() => new(new InstrumentSpec
    {
        Id = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT"),
        RawSymbol = new Symbol("BTCUSDT"),
        BaseCurrency = Currency.FromCode("BTC"),
        QuoteCurrency = Currency.FromCode("USDT"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        PricePrecision = 2,
        SizePrecision = 5,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.00001m, 5),
        MarginInit = 0.01m,
        MarginMaint = 0.20m,
        MakerFee = 0.001m,
        TakerFee = 0.001m,
        MinNotional = SmallestOrder is { } dollars ? new Money(dollars, Currency.FromCode("USDT")) : null,
        MinQuantity = SmallestQuantity is { } coin ? new Quantity(coin, 5) : null,
    });

    private CryptoPerpetual Perp() => new(new InstrumentSpec
    {
        Id = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP"),
        RawSymbol = new Symbol("BTCUSDT"),
        BaseCurrency = Currency.FromCode("BTC"),
        QuoteCurrency = Currency.FromCode("USDT"),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MarginInit = PerpMarginInit,
        MarginMaint = 0.01m,
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
    });
}
