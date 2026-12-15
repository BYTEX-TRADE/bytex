using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

// The CLI imports bars, quotes and trades from CSV, not funding rates, so this writes the two things the strategy
// needs that import-csv cannot: the perpetual's definition and the rates Binance published for it.
//
// usage: ImportFunding <catalog-directory> <BTCUSDT-fundingRate-YYYY-MM.csv>...
// Each file is one month of https://data.binance.vision/data/futures/um/monthly/fundingRate/BTCUSDT/, unzipped:
// a header line, then calc_time (unix ms), funding_interval_hours, last_funding_rate (a fraction, 0.0001 = 0.01%).
if (args.Length < 2)
{
    Console.Error.WriteLine("usage: ImportFunding <catalog-directory> <fundingRate.csv>...");
    return 2;
}

MarketKey perp = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP");

// Binance USD-M BTCUSDT as published by the venue: 0.1 tick, 0.001 BTC step, 100 USDT minimum order value, the
// standard (no VIP tier) 0.02% maker / 0.05% taker fees, and the venue-wide public margin default the engine's own
// Binance adapter uses when no key can read the brackets.
Instrument instrument = new CryptoPerpetual(new InstrumentSpec
{
    Id = perp,
    RawSymbol = new Symbol("BTCUSDT"),
    AssetClass = AssetClass.Crypto,
    InstrumentClass = InstrumentClass.Swap,
    QuoteCurrency = Currencies.USDT,
    BaseCurrency = Currencies.BTC,
    SettlementCurrency = Currencies.USDT,
    PricePrecision = 1,
    SizePrecision = 3,
    PriceIncrement = Price.Parse("0.1"),
    SizeIncrement = Quantity.Parse("0.001"),
    MinQuantity = Quantity.Parse("0.001"),
    MinNotional = Money.Parse("100 USDT"),
    MarginInit = 0.05m,
    MarginMaint = 0.025m,
    MarginSource = MarginSource.VenueWideDefault,
    MakerFee = 0.0002m,
    TakerFee = 0.0005m,
});

List<FundingRateUpdate> rates = [];
foreach (string path in args.Skip(1).Order(StringComparer.Ordinal))
{
    foreach (string line in File.ReadLines(path))
    {
        string[] f = line.Split(',');
        if (f.Length < 3 || !long.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long calcMs))
        {
            continue; // the header line
        }

        decimal intervalHours = decimal.Parse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture);
        decimal rate = decimal.Parse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture);
        UnixNanos at = UnixNanos.FromMilliseconds(calcMs);
        UnixNanos next = UnixNanos.FromMilliseconds(calcMs + (long)(intervalHours * 3_600_000m));

        // Stamped at the settlement it was paid at: that is when the rate became known and when the venue charged it.
        rates.Add(new FundingRateUpdate(perp, rate, next, at, at));
    }
}

if (rates.Count == 0)
{
    Console.Error.WriteLine("No funding rows read.");
    return 1;
}

rates.Sort((a, b) => a.EventTime.Value.CompareTo(b.EventTime.Value));
MarketArchive catalog = new(args[0]);
await catalog.WriteInstrumentsAsync([instrument]);
await catalog.WriteFundingRatesAsync(rates);
Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
    $"Added {perp}; imported {rates.Count} funding rates {rates[0].EventTime.ToDateTimeOffset():yyyy-MM-ddTHH:mm:ssZ} .. {rates[^1].EventTime.ToDateTimeOffset():yyyy-MM-ddTHH:mm:ssZ}"));
return 0;
