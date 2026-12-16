using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Examples;
using Bytex.Examples.Strategies;

namespace Bytex.Cli.Tests;

// Why: ShippedExampleTests proves the example configurations load; this runs the C# example strategy itself, the one
// the README, the getting-started guide and the community guide all point at. Its guard for an instrument the cache
// does not have is the first thing a reader with a misspelled market key meets.
public sealed class ExampleStrategyTests
{
    [Fact]
    public void Ema_cross_with_an_instrument_the_cache_does_not_have_declines_to_trade_instead_of_faulting()
    {
        Instrument instrument = TestData.BtcUsdt();
        CandleSeries candleSeries = new(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        using BacktestEngine engine = new();
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestData.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(TestData.RandomWalkBars(instrument, candleSeries, 100).Cast<IData>());

        // A market key nothing loaded: the strategy is written to log that and stand down.
        EmaCross strategy = new(new EmaCrossConfig
        {
            StrategyId = new StrategyId("EmaCross-001"),
            MarketKey = new MarketKey(new Symbol("ETHUSDT"), TestData.Sim),
            CandleSeries = candleSeries,
        });
        engine.AddStrategy(strategy);

        engine.Run();

        // Standing down is a stop, not a fault: the run ends with the strategy stopped and nothing traded.
        Assert.Equal(ComponentState.Stopped, strategy.State);
        Assert.Empty(engine.GetResult().Orders);
    }
}
