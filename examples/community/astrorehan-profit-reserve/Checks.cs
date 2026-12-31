#:project Reserve.csproj
#:project ../../../src/Bytex.Backtest/Bytex.Backtest.csproj
#:property PublishAot=false

using Astrorehan.ProfitReserve;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

var key = MarketKey.Parse("bx-market:v2/SIM/BTCUSDT");
var series = new CandleSeries(key, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
var btc = new CurrencyPair(new InstrumentSpec
{
    Id = key, RawSymbol = new Symbol("BTCUSDT"),
    AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
    BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USDT,
    PricePrecision = 2, PriceIncrement = new Price(0.01m, 2),
    SizePrecision = 5, SizeIncrement = new Quantity(0.00001m, 5),
});

static void Require(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

// Prior range [100, 200]. Check inclusivity and the memory between thresholds.
foreach (var (price, active) in new[] { (179.99m, false), (180m, true), (210m, true) })
{
    Channel gate = new(3);
    foreach (decimal observation in new[] { 150m, 100m, 200m })
    {
        gate.Observe(observation);
        Require(!gate.Active, "Warm-up");
    }
    gate.Observe(price);
    Require(gate.Active == active, "Upper threshold");
    if (price == 180m)
    {
        gate.Observe(150m);
        Require(gate.Active, "Hysteresis");
        gate.Observe(167.5m);
        Require(!gate.Active, "Lower threshold");
    }
}

var flat = new Channel(2);
foreach (var price in new[] { 10m, 10m, 10m, 10m })
{
    flat.Observe(price);
    Require(!flat.Active, "Flat range");
}
flat.Observe(11m);
Require(flat.Active, "Break a flat range");

var start = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
UnixNanos At(int i) => UnixNanos.FromDateTimeOffset(start.AddHours(i));
const int decision = 28 * 24;
const int end = decision + 48;
var config = new ReserveConfig { Series = series, End = At(end), StrategyId = new StrategyId("Reserve-001") };
foreach (var invalid in new[] { config with { Fraction = -0.1m }, config with { Fraction = 1.01m },
    config with { DelayHours = 0 }, config with { DelayHours = 24 }, config with { Rule = "unknown" } })
{
    try
    {
        _ = new Reserve(invalid);
        throw new InvalidOperationException("Invalid configuration accepted");
    }
    catch (ArgumentException)
    {
    }
}

void Check(string test, params int[] expected)
{
    using var engine = new BacktestEngine(new BacktestEngineConfig { RunId = test, StopOnRuntimeModuleFault = true });
    engine.AddInstrument(btc);
    engine.AddVenue(new SimulatedVenueConfig
    {
        Venue = new Venue("SIM"), AccountType = AccountType.Cash,
        StartingBalances = [new Money(10000m, Currencies.USDT)],
    });
    var bars = new List<IData>();
    for (int i = 0; i <= end; i++)
    {
        if (test == "gap" && i == decision + 1)
        {
            continue;
        }
        decimal close = 100m;
        if (i >= decision && test != "flat")
        {
            close = (test == "crash" && i > decision + 1) ? 40m : 120m;
        }
        Price p = btc.MakePrice(close);
        decimal volume = test == "zero" && i == decision + 1 ? 0m : 100000m;
        bars.Add(new Bar(series, p, p, p, p, btc.MakeQuantity(volume), At(i), At(i)));
    }
    engine.AddData(bars);
    engine.AddStrategy(new Reserve(config with { DelayHours = test == "slow" ? 6 : 1 }));
    engine.Run();
    var fills = engine.GetResult().Fills;
    Require(fills.Select(f => f.EventTime).SequenceEqual(expected.Select(At)), test + " timing");
    if (expected.Length > 0)
    {
        Require(fills[0].Side == OrderSide.Buy && fills[^1].Side == OrderSide.Sell, test + " direction");
        Require(fills[0].LastQty.Value == 25m && fills[^1].LastQty.Value == 25m, test + " size");
    }
    Console.WriteLine(test + " passed");
}

Check("flat");
Check("rise", decision + 1, end);
Check("gap", decision + 25, end);
Check("zero", decision + 25, end);
Check("slow", decision + 6, end);
Check("crash", decision + 1, decision + 25);
