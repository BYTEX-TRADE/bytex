#:project DownsideLeader.csproj
#:project ../../../src/Bytex.Backtest/Bytex.Backtest.csproj
#:property PublishAot=false

using System.Globalization;
using Astrorehan.DownsideLeader;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Signal = Astrorehan.DownsideLeader.Signal;

int checks = 0;
void Check(bool condition, string description)
{
    if (!condition)
    {
        throw new InvalidOperationException(description);
    }
    checks++;
}

Pair Day(decimal a, decimal b) => new(a, b);
Pair[] History(int n) => Enumerable.Repeat(Day(100m, 100m), n + 1).ToArray();

var hour = UnixNanos.NanosPerHour;
var h = History(10);
h[1] = Day(90m, 80m);
h[2] = Day(99m, 64m);
Array.Fill(h, Day(118.8m, 145.6m), 3, 8);
var bad = Signal.Evaluate(h);
Check(bad.First.Score == 0m && bad.Second.Score == -0.4m && bad.Winner == 0, "Two worst dates, a zero score is eligible");
Check(Signal.Evaluate(h, "momentum").Winner == 1, "Raw leader goes the other way");
Check(Signal.Evaluate(h, "first").Winner == 0, "Fixed-first control");
h[^1] = Day(125m, 80m);
Check(Signal.Evaluate(h, "firstOnly").Winner == 0, "First-only ignores the second return");
Check(Signal.Evaluate(h).First.Exit, "Gross product equal to one exits");
h[^1] = Day(126m, 80m);
Check(!Signal.Evaluate(h).First.Exit && Signal.Evaluate(h).Winner is null, "Hold while second leg blocks entry");
Check(new Decision(new(1m, false), new(1m, false)).Winner == 0, "Stable tie break");

CurrencyPair PairFor(string code) => new(new InstrumentSpec
{
    Id = MarketKey.Parse("bx-market:v2/SIM/" + code + "USDT"),
    RawSymbol = new Symbol(code + "USDT"),
    AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
    BaseCurrency = Currency.FromCode(code), QuoteCurrency = Currencies.USDT,
    PricePrecision = 2, PriceIncrement = new Price(.01m, 2),
    SizePrecision = 5, SizeIncrement = new Quantity(.00001m, 5),
    MakerFee = .001m, TakerFee = .001m,
});

var pairs = new[] { PairFor("BTC"), PairFor("ETH") };
var feeds = pairs.Select(p => new CandleSeries(p.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last))).ToArray();
UnixNanos At(int n) => UnixNanos.Parse("2024-01-01T00:00:00Z").AddNanos(n * hour);
const int end = 14 * 24;
var config = new DownsideLeaderConfig
{
    Series = feeds, StrategyId = new StrategyId("Study-001"), Start = At(0), End = At(end),
    Window = 10, Trail = .1m
};
foreach (var c in new[] { config with { Ranking = "unknown" }, config with { Series = [feeds[1], feeds[1]] },
    config with { LagHours = 0 }, config with { LagHours = 24 }, config with { Fraction = 1m },
    config with { Window = 9 }, config with { Trail = 0m }, config with { Start = At(end) } })
{
    bool rejected = false;
    try
    {
        _ = new DownsideLeader(c);
    }
    catch (ArgumentException)
    {
        rejected = true;
    }
    Check(rejected, "Invalid study configuration");
}

void PathTest(string name, int enter = 241, int exit = 289)
{
    using var engine = new BacktestEngine(new BacktestEngineConfig { RunId = name, StopOnRuntimeModuleFault = true });
    engine.AddVenue(new SimulatedVenueConfig
    {
        Venue = new Venue("SIM"), AccountType = AccountType.Cash, BarVolumeShare = .10m,
        StartingBalances = [new Money(10_000m, Currencies.USDT)]
    });
    int finish = name == "final" ? 288 : end;
    foreach (int i in name == "reverse" ? new[] { 1, 0 } : new[] { 0, 1 })
    {
        var pair = pairs[i];
        engine.AddInstrument(pair);
        List<IData> data = [];
        for (int t = 0; t <= finish; t++)
        {
            if (i == 1 && ((name == "entryGap" && t == 241) || (name == "exitGap" && t == 289)
                || (name == "missingClose" && t == 240)))
            {
                continue;
            }

            // Ten flat midnights, then 110, 120 and 108. The 10% trail is hit exactly.
            decimal level = i == 1 ? (t == 240 ? 105m : 100m) : t < 240 ? 100m : t == 240 ? 110m : t < 264 ? 125m : t < 288 ? 120m : 108m;
            decimal volume = name == "zero" && t == 241 ? 0m
                : (name == "thin" && t == 241) || (name == "settle" && t is 288 or 289) ? 100m : 100000m;
            Price mark = pair.MakePrice(level);
            data.Add(new Bar(feeds[i], mark, pair.MakePrice(level + 2m), pair.MakePrice(level - 2m),
                mark, pair.MakeQuantity(volume), At(t), At(t)));
        }
        engine.AddData(data);
    }
    engine.AddStrategy(new DownsideLeader(config with
    {
        Start = name == "warm" ? At(241) : At(0), End = name == "settle" ? At(288) : At(finish), LagHours = name == "delay" ? 6 : 1,
    }));
    engine.Run();
    var report = engine.GetResult();
    var fills = report.Fills;
    Check(report.FaultedStrategies.Count == 0 && report.Trades.OpenPositions == 0, name + " flat and healthy");
    Check(fills.Count == (enter == 0 ? 0 : name == "thin" ? 3 : name == "settle" ? 4 : 2), name + " fill count");
    if (enter > 0)
    {
        Check(fills[0].EventTime == At(enter) && fills[0].Side == OrderSide.Buy, name + " entry hour");
        Check(fills[^1].EventTime == At(exit) && fills[^1].Side == OrderSide.Sell, name + " exit hour");
        Check(fills.All(f => f.MarketKey == pairs[0].Id), name + " no stray peer order");
        if (name == "settle")
        {
            Check(report.TotalOrders == 2 && fills[1].LastQty.Value == 10m && fills[2].LastQty.Value == 10m
                && fills[3].LastQty.Value == 20m, "A pending exit completes without a cancel and duplicate sale");
        }
        if (name == "base")
        {
            Check(fills[0].LastQty.Value == 40m && fills[0].LastPx.Value == 126m && fills[^1].LastPx.Value == 107m,
                "Half cash at the delayed close, adverse wick on both fills");
            Check(report.Currencies.Single(x => x.Currency == Currencies.USDT).EndingBalance == 9230.68m,
                "10,000 - 40 x 19 - 5.04 - 4.28");
        }
        if (name == "thin")
        {
            Check(fills[0].LastQty.Value == 10m && fills[1].LastQty.Value == 30m && fills[1].EventTime == At(242)
                && fills[1].LastPx.Value == 125m && fills[^1].LastQty.Value == 40m, "Next open finishes a partial buy");
        }
    }
}

PathTest("base");
PathTest("reverse");
PathTest("delay", 246, 294);
PathTest("entryGap", 0);
PathTest("zero", 0);
PathTest("exitGap", exit: 290);
PathTest("missingClose", 0);
PathTest("warm", 0);
PathTest("thin");
PathTest("final", exit: 288);
PathTest("settle", exit: 290);
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{checks} assertions including 11 synthetic engine paths passed"));
