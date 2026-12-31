#:project WeightedRepricing.csproj
#:project ../../../src/Bytex.Backtest/Bytex.Backtest.csproj
#:property PublishAot=false

using System.Globalization;
using Astrorehan.WeightedRepricing;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Signal = Astrorehan.WeightedRepricing.Signal;

int checks = 0;
void Check(bool condition, string description)
{
    if (!condition)
    {
        throw new InvalidOperationException(description);
    }
    checks++;
}

Observation[][] Flat(int n) => Enumerable.Range(0, n)
    .Select(_ => Enumerable.Repeat(new Observation(100m), 2).ToArray()).ToArray();

const int window = 8;
const int decision = 8;
const int winner = 0;
const int peer = 1;
var days = Flat(decision + 1);
Check(Signal.Winner(Signal.Evaluate(days)) < 0, "Flat tape stays in cash");
days[7][winner] = new(105m);
days[8][winner] = new(110m);
var votes = Signal.Evaluate(days);
Check(Signal.Winner(votes) == winner, "Hand-computed winner");
Check(!votes[winner].Exit, "Entry is supported");
Check(Signal.Winner([votes[winner], votes[winner]]) == 0, "Ties keep the first instrument");
// The returns are 1/20 and 1/21. Squared movement is 841/176400.
Check(Math.Abs(votes[winner].Score - 1764m / 841m) < 1e-20m, "Two rising days, total gain 10%");
Check(Math.Abs(votes[winner].Limit - 16.8m / 41m) < 1e-20m, "Risk sizing from 41/420 total motion");
var single = Flat(9);
single[8][0] = new(200m);
Check(Signal.Winner(Signal.Evaluate(single)) == -1, "A single jump sits exactly at its movement mean");
Check(Signal.Evaluate(single, Variant.Simple)[0].Score == 1m, "An ordinary mean admits the jump");
Check(Signal.Evaluate(single)[1].Exit && Signal.Evaluate(single)[1].Limit == .5m,
    "Zero movement is well defined and the mean exit includes equality");
var declining = Flat(9);
declining[1][0] = new(60m);
declining[2][0] = new(100m);
declining[8][0] = new(101m);
Check(Signal.Evaluate(declining)[0].Score == 0m, "Most movement happened at low prices");
Check(Signal.Evaluate(declining, Variant.WeightedOnly)[0].Score > 0m, "The weighted-only control still buys");

CurrencyPair Spot(string code) => new(new InstrumentSpec
{
    Id = MarketKey.Parse("bx-market:v2/SIM/" + code + "USDT"),
    RawSymbol = new Symbol(code + "USDT"),
    AssetClass = AssetClass.Crypto,
    InstrumentClass = InstrumentClass.Spot,
    BaseCurrency = Currency.FromCode(code),
    QuoteCurrency = Currencies.USDT,
    PricePrecision = 2,
    PriceIncrement = new Price(.01m, 2),
    SizePrecision = 5,
    SizeIncrement = new Quantity(.00001m, 5),
    MakerFee = .001m,
    TakerFee = .001m,
    MinNotional = new Money(5m, Currencies.USDT),
});

var markets = new[] { "BNB", "PAXG" }.Select(Spot).ToArray();
var hourly = new SamplingRule(1, SamplingMethod.Hour, PriceType.Last);
var feeds = markets.Select(p => new CandleSeries(p.Id, hourly)).ToArray();
UnixNanos Time(int hour) => UnixNanos.Parse("2024-01-01T00:00:00Z").AddNanos(hour * UnixNanos.NanosPerHour);
const int signal = decision * 24;
const int stop = signal + 72;
var config = new WeightedRepricingConfig
{
    Series = feeds,
    StrategyId = new StrategyId("Fixture-001"),
    Start = Time(signal),
    End = Time(stop),
    Window = window,
    FixedSize = true,
};

foreach (var bad in new[]
{
    config with { Series = [] },
    config with { Series = [.. Enumerable.Repeat(feeds[0], feeds.Length)] },
    config with { Series = [.. feeds.Select(s => s with { Spec = hourly with { Step = 2 } })] },
    config with { Fraction = 0m },
    config with { Fraction = .51m },
    config with { Start = Time(stop) },
    config with { LagHours = 0 },
    config with { LagHours = 24 },
    config with { Trail = 1m },
    config with { Trail = 0m },
    config with { Window = 7 },
    config with { Variant = (Variant)999 },
})
{
    bool rejected = false;
    try
    {
        _ = new WeightedRepricing(bad);
    }
    catch (ArgumentException)
    {
        rejected = true;
    }
    Check(rejected, "Invalid experiment");
}

// The delayed close is 125 regardless of the entry signal's price. All paths have a known, distinct exit price.
int paths = 0;
void Replay(string name, int first = 1, int last = 25, int expectedFills = 2)
{
    using var engine = new BacktestEngine(new BacktestEngineConfig { RunId = name, StopOnRuntimeModuleFault = true });
    engine.AddVenue(new SimulatedVenueConfig
    {
        Venue = new Venue("SIM"),
        AccountType = AccountType.Cash,
        BarVolumeShare = .1m,
        StartingBalances = [new Money(10_000m, Currencies.USDT)],
    });

    int cutoff = name is "cutoff" or "settle" ? signal + 12 : stop;
    var indexes = Enumerable.Range(0, markets.Length);
    foreach (int i in name == "reverse" ? indexes.Reverse() : indexes)
    {
        var market = markets[i];
        engine.AddInstrument(market);
        var data = new List<IData>();
        for (int t = 0; t <= stop; t++)
        {
            int delta = t - signal;
            if (i == peer && ((name == "missed" && delta == 1) || (name == "late" && delta == 25)
                || (name == "gap" && delta == -24) || (name == "peerAtEnd" && delta == 12)))
            {
                continue;
            }

            decimal mark = t <= signal ? days[t / 24][i].Close
                : i != winner ? 100m : t % 24 == 0 ? 80m : delta < 12 ? 125m : 100m;
            decimal volume = i != winner ? 100_000m
                : name == "dry" && delta == 1 ? 0m
                : name == "wait" && delta == 25 ? 0m
                : name == "partial" && delta == 1 ? 100m
                : name == "cancel" && delta is >= 1 and <= 24 ? 10m
                : name == "settle" && delta is 12 or 13 ? 100m : 100_000m;
            var px = market.MakePrice(mark);
            var bar = new Bar(feeds[i], px, market.MakePrice(mark + 2m), market.MakePrice(mark - 2m),
                px, market.MakeQuantity(volume), Time(t), Time(t), name == "forming" && i == peer && delta == 0);
            data.Add(bar);
            if (name == "duplicate" && delta == 0)
            {
                data.Add(bar);
            }
        }
        engine.AddData(data);
    }
    engine.AddStrategy(new WeightedRepricing(config with
    {
        Start = name == "warm" ? Time(signal + 1) : config.Start,
        End = Time(name == "peerAtEnd" ? signal + 12 : cutoff),
        LagHours = name == "six" ? 6 : 1,
        Fraction = name == "dust" ? .00001m : .5m,
    }));
    engine.Run();
    var report = engine.GetResult();
    var fills = report.Fills;
    Check(report.FaultedStrategies.Count == 0 && report.Trades.OpenPositions == 0, name + " clean and flat");
    Check(fills.Count == expectedFills, string.Create(CultureInfo.InvariantCulture, $"{name} got {fills.Count} fills"));
    if (expectedFills > 0)
    {
        Check(report.TotalOrders == 2, name + " one buy and one sale");
        Check(fills[0].Side == OrderSide.Buy && fills[0].EventTime == Time(signal + first), name + " entry time");
        Check(fills[^1].Side == OrderSide.Sell && fills[^1].EventTime == Time(signal + last), name + " exit time");
        Check(fills.All(f => f.MarketKey == markets[winner].Id), name + " only the selected asset");
        if (name == "base")
        {
            Check(fills[0].LastQty.Value == 40m && fills[0].LastPx.Value == 126m, "Half the cash, adverse high");
            Check(fills[1].LastQty.Value == 40m && fills[1].LastPx.Value == 99m, "Adverse low");
            Check(report.Currencies.Single(x => x.Currency == Currencies.USDT).EndingBalance == 8911m,
                "10,000 - 40 x 27 - 5.04 - 3.96");
        }
        if (name == "partial")
        {
            Check(fills[0].LastQty.Value == 10m && fills[1].LastQty.Value == 30m && fills[1].LastPx.Value == 125m,
                "The next open fills the remainder");
        }
        if (name == "cancel")
        {
            Check(fills[^1].LastQty.Value == 24m, "Cancel the unfilled 16 units before selling");
        }
        if (name == "settle")
        {
            Check(fills[^1].LastQty.Value == 20m, "One closing order survives the boundary");
        }
    }
    paths++;
}

Replay("base");
Replay("reverse");
Replay("duplicate");
Replay("six", 6, 30);
Replay("missed", expectedFills: 0);
Replay("forming", expectedFills: 0);
Replay("gap", expectedFills: 0);
Replay("warm", expectedFills: 0);
Replay("dry", expectedFills: 0);
Replay("dust", expectedFills: 0);
Replay("late", last: 26);
Replay("wait", last: 26);
Replay("partial", expectedFills: 3);
Replay("cancel", expectedFills: 25);
Replay("cutoff", last: 12);
Replay("peerAtEnd", last: 12);
Replay("settle", last: 14, expectedFills: 4);
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{checks} assertions passed across {paths} engine paths."));
