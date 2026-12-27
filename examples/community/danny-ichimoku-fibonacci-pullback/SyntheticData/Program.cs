using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Bytex.Community.IFP;
using Bytex.Indicators;

const int seed = 20260317;
const string venueCode = "SIM";
const string catalogPath = "examples/community/danny-ichimoku-fibonacci-pullback/synthetic-catalog";
const string ownershipMarker = ".ifp-synthetic-fixture";
string fullCatalogPath = Path.GetFullPath(catalogPath);
if (!fullCatalogPath.EndsWith(Path.Combine("examples", "community", "danny-ichimoku-fibonacci-pullback", "synthetic-catalog"), StringComparison.OrdinalIgnoreCase))
{
    throw new InvalidOperationException($"Refusing unexpected generated catalog path: {fullCatalogPath}");
}
if (Directory.Exists(fullCatalogPath))
{
    string marker = Path.Combine(fullCatalogPath, ownershipMarker);
    if (!File.Exists(marker))
    {
        throw new InvalidOperationException($"Existing directory is not marked as IFP-generated; refusing to replace it: {fullCatalogPath}");
    }
    Directory.Delete(fullCatalogPath, recursive: true);
}
Venue venue = new(venueCode);
MarketKey market = new(new Symbol("BTCUSDT-PERP"), venue);
CandleSeries h1 = new(market, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
CryptoPerpetual instrument = new(new InstrumentSpec
{
    Id = market,
    AssetClass = AssetClass.Crypto,
    InstrumentClass = InstrumentClass.Swap,
    QuoteCurrency = Currencies.USDT,
    BaseCurrency = Currencies.BTC,
    SettlementCurrency = Currencies.USDT,
    IsInverse = false,
    PricePrecision = 1,
    SizePrecision = 3,
    PriceIncrement = new Price(0.1m, 1),
    SizeIncrement = new Quantity(0.001m, 3),
    MinQuantity = new Quantity(0.001m, 3),
    Multiplier = new Quantity(1m, 0),
    MarginInit = 0.05m,
    MarginMaint = 0.025m,
    MakerFee = 0.0002m,
    TakerFee = 0.0005m,
});

// Prices are a fixed, hand-authored sequence. The documented seed affects only candle volume so a code change
// cannot silently turn the fixture into a performance-tuned price path.
List<(decimal Open, decimal High, decimal Low, decimal Close)> candles = [];
void Add(decimal o, decimal h, decimal l, decimal c) => candles.Add((o, h, l, c));
for (int i = 0; i < 52; i++)
{
    Add(100, 102, 98, 100);
}
Add(100, 105, 90, 100); // bullish origin low
Add(100, 133, 110, 130); Add(130, 163, 125, 160); Add(160, 193, 155, 190);
Add(190, 223, 185, 220); Add(220, 253, 215, 250); Add(250, 273, 245, 270);
Add(270, 299, 265, 290); Add(290, 300, 285, 290); // bullish impulse high
Add(290, 290, 135, 140); Add(140, 150, 135, 145); Add(145, 155, 140, 150);
Add(150, 159, 145, 150); Add(150, 161, 150, 160); // confirmed pullback, breakout close
Add(160, 165, 155, 160); Add(160, 450, 160, 400); // entry fill, then 2R target touched
Add(400, 405, 390, 400);
for (int i = 0; i < 52; i++)
{
    Add(650, 900, 500, 650); // synthetic cloud transition into a high-volatility bearish regime
}
for (int i = 0; i < 26; i++)
{
    Add(650, 900, 500, 650); // allow delayed Ichimoku spans to move beyond the earlier bull range
}
Add(650, 680, 640, 660); Add(660, 675, 645, 650); Add(650, 670, 630, 640);
Add(640, 665, 625, 635); Add(635, 660, 620, 630);
Add(630, 700, 600, 650); // bearish impulse origin high
Add(650, 660, 580, 600); Add(600, 610, 530, 550); Add(550, 560, 450, 470);
Add(470, 480, 380, 400); Add(400, 410, 300, 350); // bearish impulse low
Add(350, 380, 340, 370); Add(370, 460, 360, 450); Add(450, 540, 440, 530);
Add(530, 620, 605, 610); Add(610, 612, 590, 600); // confirmed low; close breaks previous low in fib zone
Add(600, 900, 600, 850); // short protective stop touched
Add(550, 560, 540, 550);
Add(550, 900, 550, 850); // entry can fill on the prior bar; this next bar crosses the attached stop

Random random = new(seed);
UnixNanos start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero));
List<Bar> bars = new(candles.Count);
for (int i = 0; i < candles.Count; i++)
{
    (decimal open, decimal high, decimal low, decimal close) = candles[i];
    UnixNanos time = start.AddNanos((long)(i + 1) * h1.Spec.IntervalNanos);
    bars.Add(new Bar(h1, instrument.MakePrice(open), instrument.MakePrice(high), instrument.MakePrice(low),
        instrument.MakePrice(close), instrument.MakeQuantity(random.Next(500, 2_001)), time, time));
}

MarketArchive archive = new(catalogPath);
await archive.WriteInstrumentsAsync([instrument]);
await archive.WriteBarsAsync(bars);
await File.WriteAllTextAsync(Path.Combine(fullCatalogPath, ownershipMarker), $"IFP synthetic fixture; seed={seed}; bars={bars.Count}{Environment.NewLine}");
Console.WriteLine($"Wrote {bars.Count} deterministic H1 bars (seed {seed}) for {market} to {catalogPath}.");

Ichimoku ichimoku = new(9, 26, 52);
RelativeStrengthIndex rsi = new(14);
ConfirmedFractalDetector fractals = new();
FibonacciImpulseTracker impulses = new();
List<ConfirmedFractal> swings = [];
IfpSignalResult? lastSignal = null;
Bar? previous = null;
for (int i = 0; i < bars.Count; i++)
{
    Bar bar = bars[i];
    ichimoku.Update(bar);
    rsi.Update(bar);
    foreach (ConfirmedFractal swing in fractals.Add(bar))
    {
        swings.Add(swing);
        impulses.Add(swing);
    }
    lastSignal = IfpSignalEvaluator.Evaluate(new IfpSignalInput(bar, previous, i,
        ichimoku.IsInitialized, ichimoku.IsInitialized ? ichimoku.CloudTop : null,
        ichimoku.IsInitialized ? ichimoku.CloudBottom : null,
        rsi.IsInitialized, rsi.IsInitialized ? rsi.Value : null, impulses.Current, swings));
    if (lastSignal.Signal != IfpSignal.NoTrade)
    {
        Console.WriteLine($"Qualified {lastSignal.Signal} at bar {i}: close {bar.Close.Value}, RSI {rsi.Value}, cloud {ichimoku.CloudBottom}..{ichimoku.CloudTop}, zone {impulses.Current?.ZoneLow}..{impulses.Current?.ZoneHigh}.");
    }
    previous = bar;
}
Console.WriteLine($"Last signal: {lastSignal?.Signal}; RSI {rsi.Value}; cloud {ichimoku.CloudBottom}..{ichimoku.CloudTop}; " +
    $"impulse {impulses.Current?.Direction} zone {impulses.Current?.ZoneLow}..{impulses.Current?.ZoneHigh}; " +
    $"short rejections: {string.Join(",", lastSignal?.ShortRejections ?? [])}");
