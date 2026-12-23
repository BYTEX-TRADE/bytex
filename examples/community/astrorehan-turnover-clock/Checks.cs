#:project Impact.csproj
#:project ../../../src/Bytex.Backtest/Bytex.Backtest.csproj
#:property PublishAot=false

using Astrorehan.Turnover;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

var key = MarketKey.Parse("bx-market:v2/SIM/BTCUSDT");
var series = new CandleSeries(key, new SamplingRule(1, SamplingMethod.Day, PriceType.Last));
var btc = new CurrencyPair(new InstrumentSpec
{
    Id = key, RawSymbol = new Symbol("BTCUSDT"),
    AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
    BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USDT,
    PricePrecision = 2, PriceIncrement = new Price(0.01m, 2),
    SizePrecision = 5, SizeIncrement = new Quantity(0.00001m, 5),
});
var start = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
UnixNanos At(int i) => UnixNanos.FromDateTimeOffset(start.AddDays(i));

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
    // Through day 28 the market gains two on odd days and gives back one on even days.
    // The turnover assignment changes the filter while keeping that path identical.
    for (int i = 0; i <= 37; i++)
    {
        if ((test == "entryGap" && i == 29) || (test == "holdingGap" && i == 30))
        {
            continue;
        }
        decimal price = 100m + i / 2 + (i % 2 == 1 ? 2m : 0m);
        if (test == "flat" || (test == "afterSignal" && i >= 29))
        {
            price = 100m;
        }
        Price p = btc.MakePrice(price);
        decimal volume = (i % 2 == 0) != (test == "expensiveUp") ? 10000m : 1000m;
        bars.Add(new Bar(series, p, p, p, p, btc.MakeQuantity(volume), At(i), At(i)));
    }
    engine.AddData(bars);
    engine.AddStrategy(new Impact(new ImpactConfig
    {
        StrategyId = new StrategyId("Impact-001"), Series = series,
        FirstSignal = At(0), LiquidateAt = At(37),
    }));
    engine.Run();
    var fills = engine.GetResult().Fills;
    if (!fills.Select(f => f.EventTime).SequenceEqual(expected.Select(At))
        || (fills.Count > 0 && (fills.First().Side != OrderSide.Buy || fills.Last().Side != OrderSide.Sell)))
    {
        throw new InvalidOperationException(test + " unexpected fills");
    }
    Console.WriteLine(test + " passed");
}

Check("noPyramiding", 29, 37);
Check("expensiveUp");
Check("flat");
Check("entryGap");
Check("holdingGap", 29, 31);
Check("afterSignal", 29, 36);
