#:project Relay.csproj
#:project ../../../src/Bytex.Backtest/Bytex.Backtest.csproj
#:property PublishAot=false

using Astrorehan.RecoveryRelay;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

static void Require(bool ok, string message)
{
    if (!ok)
    {
        throw new InvalidOperationException(message);
    }
}

var clock = new ExitClock(100m);
for (int i = 1; i <= 10; i++)
{
    Require(clock.Observe(90m, 1m, false) == (i == 10), "Ten 10% deficits");
}
Require(!clock.Observe(100m, 1m, false) && clock.Area == 0m, "Touch resets the clock");
Require(!clock.Observe(110m, 1m, false) && clock.Observe(88m, 1m, false), "Depth at new high");
var recovery = new Recovery(3);
foreach (var price in new[] { 100m, 90m, 80m })
{
    Require(recovery.Observe(price) is null, "Warm-up");
}
Require(recovery.Observe(101m) == 0.3m, "Breakout captures prior deficits");
Require(recovery.Observe(101m) is null && recovery.Observe(102m) == 0m, "Strict high");

CurrencyPair Pair(string asset) => new(new InstrumentSpec
{
    Id = MarketKey.Parse("bx-market:v2/SIM/" + asset + "USDT"), RawSymbol = new Symbol(asset + "USDT"),
    AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
    BaseCurrency = Currency.FromCode(asset), QuoteCurrency = Currencies.USDT,
    PricePrecision = 2, PriceIncrement = new Price(0.01m, 2),
    SizePrecision = 5, SizeIncrement = new Quantity(0.00001m, 5),
});
var pairs = new[] { Pair("BTC"), Pair("ETH") };
var series = pairs.Select(p => new CandleSeries(p.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last))).ToArray();
var start = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
UnixNanos At(int i) => UnixNanos.FromDateTimeOffset(start.AddHours(i));
const int end = 6 * 24;
var config = new RelayConfig { Series = series, End = At(end), StrategyId = new StrategyId("Relay-001"),
    Window = 3, Budget = 0.2m };
foreach (var invalid in new[] { config with { Fraction = 1m }, config with { Budget = 0m },
    config with { LagHours = 0 }, config with { LagHours = 24 }, config with { Series = [series[0], series[0]] } })
{
    try
    {
        _ = new Relay(invalid);
        throw new InvalidOperationException("Invalid input accepted");
    }
    catch (ArgumentException)
    {
    }
}

void Check(string test, int winner = 0, int entry = 73, int exit = 121)
{
    using var engine = new BacktestEngine(new BacktestEngineConfig { RunId = test, StopOnRuntimeModuleFault = true });
    engine.AddVenue(new SimulatedVenueConfig
    {
        Venue = new Venue("SIM"), AccountType = AccountType.Cash,
        StartingBalances = [new Money(10000m, Currencies.USDT)],
    });
    foreach (int i in test == "reverse" ? new[] { 1, 0 } : new[] { 0, 1 })
    {
        var pair = pairs[i];
        engine.AddInstrument(pair);
        List<IData> bars = [];
        for (int t = 0; t <= end; t++)
        {
            if (i == 1 && ((test == "entryGap" && t == 73) || (test == "exitGap" && t == 121)
                || (test == "missingPeer" && t == 72)))
            {
                continue;
            }
            // Both cross 90 together. Only the first asset had a 20-point drawdown.
            decimal close = t < 24 ? 90m : t < 72 ? (i == 0 ? 70m : 90m) : t < 96 ? 100m : 90m;
            if (test == "crash" && t >= 96)
            {
                close = 60m;
            }
            Price price = pair.MakePrice(close);
            decimal volume = test == "zero" && t == 73 ? 0m : 100000m;
            bars.Add(new Bar(series[i], price, price, price, price, pair.MakeQuantity(volume), At(t), At(t)));
        }
        engine.AddData(bars);
    }
    engine.AddStrategy(new Relay(config with
    {
        LagHours = test == "slow" ? 6 : 1,
        Rule = test is "reverseTie" or "depth" or "second" ? test : "relay",
    }));
    engine.Run();
    var fills = engine.GetResult().Fills;
    Require(fills.Count == (entry == 0 ? 0 : 2), test + " fill count");
    if (entry > 0)
    {
        Require(fills.All(f => f.MarketKey == pairs[winner].Id && f.LastQty.Value == 60m), test + " size or market");
        Require(fills[0].Side == OrderSide.Buy && fills[0].EventTime == At(entry), test + " entry");
        Require(fills[1].Side == OrderSide.Sell && fills[1].EventTime == At(exit), test + " exit");
    }
    Console.WriteLine(test + " passed");
}

Check("race");
Check("reverse");
Check("crash", exit: 97);
Check("depth", exit: end);
Check("reverseTie", winner: 1);
Check("second", winner: 1);
Check("slow", entry: 78, exit: 126);
Check("entryGap", entry: 0);
Check("missingPeer", entry: 0);
Check("zero", entry: 0);
Check("exitGap", exit: 122);
