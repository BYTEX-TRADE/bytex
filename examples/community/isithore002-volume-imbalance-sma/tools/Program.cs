using System.Globalization;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Core.Serialization;
using Bytex.Data;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
var start = UnixNanos.Parse("2025-01-01T00:00:00Z");
var end = start.AddNanos(14 * UnixNanos.NanosPerMinute + 20 * UnixNanos.NanosPerSecond);
var instrument = new CurrencyPair(new InstrumentSpec {
    Id = new MarketKey(new Symbol("BTCUSDT"), new Venue("SIM")),
    AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
    QuoteCurrency = Currencies.USDT, BaseCurrency = Currencies.BTC,
    PricePrecision = 2, SizePrecision = 6,
    PriceIncrement = new Price(0.01m, 2), SizeIncrement = new Quantity(0.000001m, 6),
    MinQuantity = new Quantity(0.00001m, 6), MakerFee = 0.001m, TakerFee = 0.001m
});
var catalog = new MarketArchive(Path.GetFullPath("catalog"));
if (args[0] == "generate")
{
    // Fixed scenario anchors and counts, with seeded cent-level jitter.
    var random = new Random(40721);
    int[] anchors = [100, 99, 102, 105, 109, 96, 93, 95, 101, 106, 111, 103, 98, 100];
    int[] counts = [2, 2, 5, 9, 7, 8, 5, 2, 6, 9, 8, 7, 5, 3];
    var ticks = new List<TradeTick>();
    for (int minute = 0; minute < anchors.Length; minute++)
    {
        for (int i = 0; i < counts[minute]; i++)
        {
            int sec = 5 + i * 5;
            if (minute == 3 && i == 1) sec = 5; // Same timestamp, distinct trade ids, ordered input.
            decimal drift = (minute == 0 ? 0 : Math.Sign(anchors[minute] - anchors[minute - 1])) * i * 0.1m;
            decimal price = anchors[minute] + drift + random.Next(-2, 3) * 0.01m;
            bool buy = minute < 2 ? i % 2 == 0 : anchors[minute] >= anchors[minute - 1];
            decimal size = minute == 3 && i == 2 ? 7m : (i % 3 == 0 ? 2m : 1m);
            var time = start.AddNanos((minute * 60L + sec) * UnixNanos.NanosPerSecond);
            ticks.Add(new TradeTick(instrument.Id, instrument.MakePrice(price), instrument.MakeQuantity(size),
                buy ? AggressorSide.Buyer : AggressorSide.Seller, new TradeId($"t{ticks.Count:D4}"), time, time));
        }
    }
    // Final short, sub-threshold balanced segment; the incomplete time window ends before its boundary.
    var tail = start.AddNanos((14 * 60L + 5) * UnixNanos.NanosPerSecond);
    ticks.Add(new TradeTick(instrument.Id, instrument.MakePrice(100m), instrument.MakeQuantity(0.25m), AggressorSide.Buyer, new TradeId($"t{ticks.Count:D4}"), tail, tail));
    ticks.Add(new TradeTick(instrument.Id, instrument.MakePrice(100m), instrument.MakeQuantity(0.25m), AggressorSide.Seller, new TradeId($"t{ticks.Count:D4}"), tail.AddNanos(5 * UnixNanos.NanosPerSecond), tail.AddNanos(5 * UnixNanos.NanosPerSecond)));
    await catalog.WriteInstrumentsAsync([instrument]);
    await catalog.WriteTradeTicksAsync(ticks);
    File.WriteAllLines("trades.csv", new [] { "id,eventNs,createdNs,price,size,side" }.Concat(ticks.Select(t => $"{t.TradeId.Value},{t.EventTime.Value},{t.CreatedTime.Value},{t.Price.Value},{t.Size.Value},{t.Aggressor}")));
    Console.WriteLine($"Wrote {ticks.Count} trades, {start.Value} to {end.Value}");
}
else if (args[0] is "stress" or "signal")
{
    var cutoff = start.AddNanos(9 * UnixNanos.NanosPerMinute);
    bool signal = args[0] == "signal";
    var limit = cutoff.AddNanos(signal ? 2 * UnixNanos.NanosPerMinute : 20 * UnixNanos.NanosPerSecond);
    var original = await catalog.TradeTicksAsync(instrument.Id, start, limit);
    var stressed = original.Select(t => t.EventTime > cutoff
        ? t with { Price = instrument.MakePrice(signal ? 99m : 90m), Aggressor = AggressorSide.Seller }
        : t).ToArray();
    var stressCatalog = new MarketArchive(Path.GetFullPath(args[0] + "-catalog"));
    await stressCatalog.WriteInstrumentsAsync([instrument]);
    await stressCatalog.WriteTradeTicksAsync(stressed);
    File.WriteAllLines(args[0] + "-trades.csv", new [] { "id,eventNs,createdNs,price,size,side" }.Concat(stressed.Select(t => $"{t.TradeId.Value},{t.EventTime.Value},{t.CreatedTime.Value},{t.Price.Value},{t.Size.Value},{t.Aggressor}")));
    Console.WriteLine($"{args[0]} catalog: {stressed.Length} rows, unchanged through 09:00, then {(signal ? 99 : 90)} price through {limit}.");
}
else if (args[0] == "probe")
{
    var loaded = await catalog.TradeTicksAsync(instrument.Id, start, end);
    File.WriteAllLines("archive-roundtrip.csv", new [] { "id,eventNs,createdNs,price,size,side" }.Concat(loaded.Select(t => $"{t.TradeId.Value},{t.EventTime.Value},{t.CreatedTime.Value},{t.Price.Value},{t.Size.Value},{t.Aggressor}")));
    var a = new CandleSeries(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last), CandleOrigin.Computed);
    var b = new CandleSeries(instrument.Id, new SamplingRule(5, SamplingMethod.VolumeImbalance, PriceType.Last), CandleOrigin.Computed);
    using var engine = new BacktestEngine(new BacktestEngineConfig { RunId = "probe", StopOnRuntimeModuleFault = true });
    engine.AddInstrument(catalog.Instrument(instrument.Id)!);
    engine.AddVenue(new SimulatedVenueConfig { Venue = instrument.Venue, AccountType = AccountType.Cash, StartingBalances = [new Money(1000m, Currencies.USDT), new Money(0m, Currencies.BTC)] });
    var probe = new BarProbe(a, b);
    engine.AddRuntimeModule(probe);
    engine.AddData(loaded.Cast<IData>());
    engine.Run(start, end);
    File.WriteAllLines("actual-bars.csv", new [] { "series,eventNs,createdNs,open,high,low,close,volume" }.Concat(probe.Rows));
    File.WriteAllLines("observed-trade-order.txt", probe.Trades);
    Console.WriteLine($"Probe dispatched {engine.Iteration} trades, {probe.Rows.Count} completed bars; faulted={probe.IsFaulted}");
    if (probe.IsFaulted) return 1;
}
return 0;

sealed class BarProbe(CandleSeries a, CandleSeries b) : RuntimeModule
{
    public List<string> Rows { get; } = [];
    public List<string> Trades { get; } = [];
    protected override void OnStart()
    {
        SubscribeBars(a);
        SubscribeBars(b);
        SubscribeTradeTicks(a.MarketKey);
    }
    protected override void OnBar(Bar bar) =>
        Rows.Add($"{(bar.CandleSeries == a ? "A" : "B")},{bar.EventTime.Value},{bar.CreatedTime.Value},{bar.Open.Value},{bar.High.Value},{bar.Low.Value},{bar.Close.Value},{bar.Volume.Value}");
    protected override void OnTradeTick(TradeTick tick) => Trades.Add(tick.TradeId.Value);
}