#:project ../../../src/Bytex.Adapters.Bybit/Bytex.Adapters.Bybit.csproj
#:project ../../../src/Bytex.Data/Bytex.Data.csproj
#:property PublishAot=false

using Bytex.Adapters.Bybit;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

// File-based .NET 10 app. The plugin itself needs neither network access nor a data adapter.
string path = args.Single();
if (Directory.Exists(path))
{
    throw new IOException($"Choose a new catalog directory to avoid overlapping segments: {path}");
}

DateTimeOffset start = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
DateTimeOffset end = start.AddYears(1);
using BybitHttp http = new(new BybitDataClientConfig { ProductType = BybitProductType.Linear });
MarketArchive catalog = new(path);
foreach (CryptoPerpetual instrument in new[]
{
    Contract(Currencies.ETH, new Price(0.01m, 2), new Quantity(0.01m, 2), 2000m),
    Contract(Currencies.BTC, new Price(0.10m, 2), new Quantity(0.001m, 3), 150m),
})
{
    CandleSeries series = new(instrument.Id, new SamplingRule(4, SamplingMethod.Hour, PriceType.Last));
    // The bar API bounds the upper end by open time. Request exactly the bars closing in (start, end].
    var bars = await BybitHistory.FetchBarsAsync(http, instrument, series, start.AddHours(4), end.AddHours(-4));
    var rates = await BybitHistory.FetchFundingRatesAsync(http, instrument.Id, start.AddHours(8), end);
    CheckTimes(bars.Select(b => b.EventTime), 4);
    CheckTimes(rates.Select(r => r.EventTime), 8);
    await catalog.WriteInstrumentsAsync([instrument]);
    await catalog.WriteBarsAsync(bars);
    await catalog.WriteFundingRatesAsync(rates);
}

void CheckTimes(IEnumerable<UnixNanos> actual, int hours)
{
    var expected = Enumerable.Range(1, (end - start).Days * 24 / hours)
        .Select(i => UnixNanos.FromDateTimeOffset(start.AddHours(i * hours)));
    if (!actual.SequenceEqual(expected))
    {
        throw new InvalidDataException("Bybit history is incomplete or out of order.");
    }
}

// Pin the Bybit linear market-order filters and first margin tier so future listing changes
// (or the instrument provider's wall-clock timestamp) cannot change this replay.
static CryptoPerpetual Contract(Currency asset, Price tick, Quantity step, decimal maxMarketSize)
{
    string symbol = asset.Code + "USDT";
    return new CryptoPerpetual(new InstrumentSpec
    {
        Id = BybitVenue.ToMarketKey(symbol, BybitProductType.Linear),
        RawSymbol = new Symbol(symbol),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = asset,
        QuoteCurrency = Currencies.USDT,
        PricePrecision = tick.Precision,
        PriceIncrement = tick,
        SizePrecision = step.Precision,
        SizeIncrement = step,
        MinQuantity = step,
        MaxQuantity = new Quantity(maxMarketSize, step.Precision),
        MinNotional = new Money(5m, Currencies.USDT),
        MarginInit = 0.0066m,
        MarginMaint = 0.0033m,
        MarginSource = MarginSource.VenuePerContract,
        MaxLeverage = 150m,
        MakerFee = 0.0002m,
        TakerFee = 0.00055m,
    });
}
