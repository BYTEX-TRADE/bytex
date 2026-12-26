using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

string output = args.Length > 0 ? args[0] : "catalog-synthetic";
int count = args.Length > 1 && int.TryParse(args[1], out int parsed) ? parsed : 5000;
int seed = args.Length > 2 && int.TryParse(args[2], out int parsedSeed) ? parsedSeed : 7;
string mode = args.Length > 3 ? args[3].ToLowerInvariant() : "random";

var venue = new Venue("SIM");
var instrument = new CurrencyPair(new InstrumentSpec
{
    Id = new MarketKey(new Symbol("BTCUSDT"), venue),
    AssetClass = AssetClass.Crypto,
    InstrumentClass = InstrumentClass.Spot,
    QuoteCurrency = Currencies.USDT,
    BaseCurrency = Currencies.BTC,
    PricePrecision = 2,
    SizePrecision = 6,
    PriceIncrement = new Price(0.01m, 2),
    SizeIncrement = new Quantity(0.000001m, 6),
    MinQuantity = new Quantity(0.00001m, 6),
    MakerFee = 0.001m,
    TakerFee = 0.001m,
});

var candleSeries = new CandleSeries(
    instrument.Id,
    new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

var random = new Random(seed);
var bars = new List<Bar>(count);
decimal price = 50_000m;
UnixNanos timestamp = UnixNanos.FromDateTimeOffset(
    new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

for (int i = 0; i < count; i++)
{
    decimal open = price;
    decimal close = mode switch
    {
        "up" => 100m + i * 0.5m,
        "down" => 400m - i * 0.5m,
        "alternating" => i % 2 == 0 ? open * 1.002m : open * 0.998m,
        "regime" => i < 250 ? 100m + i * 0.5m : open * (1m + (decimal)(random.NextDouble() - 0.5) * 0.004m),
        _ => Math.Max(1m, open + (decimal)(random.NextDouble() - 0.48) * open * 0.002m),
    };
    decimal high = Math.Max(open, close) + (decimal)random.NextDouble() * price * 0.001m;
    decimal low = Math.Min(open, close) - (decimal)random.NextDouble() * price * 0.001m;
    decimal volume = 1m + (decimal)random.NextDouble() * 10m;
    timestamp = timestamp.AddNanos(candleSeries.Spec.IntervalNanos);
    bars.Add(new Bar(
        candleSeries,
        instrument.MakePrice(open),
        instrument.MakePrice(high),
        instrument.MakePrice(low),
        instrument.MakePrice(close),
        instrument.MakeQuantity(volume),
        timestamp,
        timestamp));
    price = close;
}

var catalog = new MarketArchive(output);
catalog.WriteInstrumentsAsync([instrument]).GetAwaiter().GetResult();
catalog.WriteBarsAsync(bars).GetAwaiter().GetResult();
Console.WriteLine($"Wrote {count} synthetic hourly bars in {mode} mode with seed {seed} to {catalog.RootPath}");
