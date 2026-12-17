#:project ../../../src/Bytex.Data/Bytex.Data.csproj
#:property JsonSerializerIsReflectionEnabledByDefault=true
#:property PublishAot=false

// Builds the catalog this strategy's backtest reads, from the files fetch-data.sh downloaded and checked:
//   - the Binance USD-M BTCUSDT perpetual, with the venue's published tick, step, minimums, fees and margin;
//   - its 4-hour klines, stamped at their close (open time + interval), which is when a bar is known;
//   - its funding rates, which the CLI's import-csv cannot load and without which a perpetual is held for nothing.
//
// Usage, from the repository root:
//   dotnet run examples/community/vincentofweb3-funding-aware-trend/prepare-catalog.cs -- <data-dir> <catalog-dir>

using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: prepare-catalog.cs <data-dir> <catalog-dir>");
    return 2;
}

string dataDir = args[0];
string catalogDir = args[1];

MarketKey marketKey = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP");

// Binance USD-M BTCUSDT: tick 0.10, step 0.001, minimum 0.001 and 100 USDT notional; regular-tier fees of 0.02 %
// maker and 0.05 % taker; and the venue-wide default margin of 5 % initial and 2.5 % maintenance that the engine's
// own Binance adapter uses when no key can read the per-contract brackets.
CryptoPerpetual instrument = new(new InstrumentSpec
{
    Id = marketKey,
    RawSymbol = new Symbol("BTCUSDT"),
    AssetClass = AssetClass.Crypto,
    InstrumentClass = InstrumentClass.Swap,
    BaseCurrency = Currencies.BTC,
    QuoteCurrency = Currencies.USDT,
    SettlementCurrency = Currencies.USDT,
    PricePrecision = 1,
    SizePrecision = 3,
    PriceIncrement = new Price(0.1m, 1),
    SizeIncrement = new Quantity(0.001m, 3),
    MinQuantity = new Quantity(0.001m, 3),
    MinNotional = new Money(100m, Currencies.USDT),
    MakerFee = 0.0002m,
    TakerFee = 0.0005m,
    MarginInit = 0.05m,
    MarginMaint = 0.025m,
    MarginSource = MarginSource.VenueWideDefault,
});

MarketArchive catalog = new(catalogDir);
await catalog.WriteInstrumentsAsync([instrument]);

foreach ((string interval, string step, long minutes) in new[] { ("4h", "hour/4", 240L) })
{
    CandleSeries series = CandleSeries.Parse($"bx-candle:v2/BINANCE/BTCUSDT-PERP/{step}/last/provider");
    List<Bar> bars = [];
    foreach (string file in Directory.GetFiles(dataDir, $"BTCUSDT-{interval}-*.csv").Order(StringComparer.Ordinal))
    {
        foreach (string[] f in Rows(file))
        {
            // Stamped at the close, open + interval exactly: Binance's own close_time is one millisecond short of it.
            UnixNanos close = UnixNanos.FromMilliseconds(long.Parse(f[0], CultureInfo.InvariantCulture) + (minutes * 60_000L));
            bars.Add(new Bar(series, Px(f[1]), Px(f[2]), Px(f[3]), Px(f[4]), new Quantity(Dec(f[5]), 3), close, close));
        }
    }

    await catalog.WriteBarsAsync(bars);
    Console.WriteLine($"{series}: {bars.Count} bars, {bars[0].EventTime} .. {bars[^1].EventTime}");
}

List<FundingRateUpdate> funding = [];
foreach (string file in Directory.GetFiles(dataDir, "BTCUSDT-fundingRate-*.csv").Order(StringComparer.Ordinal))
{
    foreach (string[] f in Rows(file))
    {
        // calc_time is when the rate was settled; the rate is a fraction of the notional (0.0001 = 0.01 %).
        UnixNanos at = UnixNanos.FromMilliseconds(long.Parse(f[0], CultureInfo.InvariantCulture));
        funding.Add(new FundingRateUpdate(marketKey, Dec(f[2]), null, at, at));
    }
}

await catalog.WriteFundingRatesAsync(funding);
Console.WriteLine($"funding: {funding.Count} settlements, mean rate {funding.Average(r => r.Rate).ToString("0.000000", CultureInfo.InvariantCulture)}");
return 0;

Price Px(string text) => instrument.MakePrice(Dec(text));

static decimal Dec(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

// Every file has a header line; a data line starts with a digit.
static IEnumerable<string[]> Rows(string path) =>
    File.ReadLines(path).Where(l => l.Length > 0 && char.IsAsciiDigit(l[0])).Select(l => l.Split(','));
