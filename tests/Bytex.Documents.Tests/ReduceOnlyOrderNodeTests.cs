using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

public sealed class ReduceOnlyOrderNodeTests
{
    // A reduce-only order exists to act on an open position, so "only when flat" (on by default) cannot apply to it.
    [Theory]
    [InlineData(OmsType.Netting)]
    [InlineData(OmsType.Hedging)]
    public void A_reduce_only_order_used_as_the_exit_closes_the_position(OmsType oms)
    {
        Instrument instrument = SizingBoundaryTests.Perp();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        StrategyDocument document = Fixtures.Example("ema-cross");
        document = document with
        {
            Instruments = [new InstrumentRef { Ref = "primary", MarketKey = instrument.Id.ToString() }],
            Nodes = [.. document.Nodes.Select(node => node.Id != "exit" ? node : node with
            {
                Type = "act.order",
                Params = JsonSerializer.SerializeToElement(new { side = "sell", reduceOnly = true, sizing = new { mode = "fixed", value = 0.5m } }),
            })],
        };

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "reduce-only" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Margin,
            OmsType = oms,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
        });
        engine.AddData(Fixtures.RandomWalkBars(instrument, series, 3000, startPrice: 3_000m).Cast<IData>());
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = document }));
        engine.Run();

        Assert.Contains(engine.GetResult().Positions, p => p.TsClosed is not null);
        Assert.DoesNotContain(engine.TradingRuntime.Cache.PositionsOpen(), p => p.IsShort);
    }
}
