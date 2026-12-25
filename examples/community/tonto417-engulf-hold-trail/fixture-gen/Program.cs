using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Bytex.Examples;

string outPath = args.Length > 0 ? args[0] : "./fixture-catalog";
Instrument instrument = TestData.BtcUsdt();
CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
var precision = instrument.PricePrecision;
var sizePrecision = instrument.SizePrecision;

// Deterministic minute bars starting 2025-01-01T00:01:00Z
// Includes: baseline bars, a downward gap, a qualifying bullish engulfing reversal,
// an upward move to ratchet the 1.5% trailing stop, and a sharp drop to trigger the exit.
(decimal Open, decimal High, decimal Low, decimal Close, decimal Vol)[] ohlcv =
[
    (50000m, 50050m, 49950m, 50010m, 10m), // 0: baseline
    (50010m, 50040m, 49960m, 49990m, 10m), // 1: baseline
    (49990m, 50020m, 49950m, 49980m, 10m), // 2: baseline
    // Downward gap: closes at 49980, next bar opens at 49500 (-480 gap)
    (49500m, 49520m, 49300m, 49350m, 15m), // 3: bearish candle (prior to engulfing)
    (49300m, 49700m, 49280m, 49680m, 25m), // 4: bullish engulfing (open < 49350, close > 49500)
    (49680m, 50200m, 49650m, 50150m, 20m), // 5: follow-through up
    (50150m, 50800m, 50100m, 50750m, 22m), // 6: ratchets trail stop (~49988.75 at 1.5% below 50750)
    (50750m, 51200m, 50700m, 51100m, 24m), // 7: ratchets trail stop (~50333.50 at 1.5% below 51100)
    (51100m, 51120m, 50000m, 50100m, 30m), // 8: drops >1.5% from 51100 -> exercises trailing exit
    (50100m, 50150m, 49000m, 49100m, 15m), // 9: post-exit settle
    (50000m, 50100m, 49950m, 50050m, 12m), // 10: post-exit settle
];

long startNs = new DateTimeOffset(2025, 1, 1, 0, 1, 0, TimeSpan.Zero).ToUnixTimeMilliseconds() * 1_000_000L;
const long minuteNs = 60_000_000_000L;

var bars = new List<Bar>(ohlcv.Length);
for (int i = 0; i < ohlcv.Length; i++)
{
    var (o, h, l, c, v) = ohlcv[i];
    var ts = new UnixNanos(startNs + i * minuteNs);
    bars.Add(new Bar(
        series,
        instrument.MakePrice(o),
        instrument.MakePrice(h),
        instrument.MakePrice(l),
        instrument.MakePrice(c),
        instrument.MakeQuantity(v),
        ts,
        ts));
}

MarketArchive catalog = new(outPath);
catalog.WriteInstrumentsAsync([instrument]).GetAwaiter().GetResult();
catalog.WriteBarsAsync(bars).GetAwaiter().GetResult();
Console.WriteLine($"Wrote fixture catalog ({bars.Count} bars) to {catalog.RootPath}");
