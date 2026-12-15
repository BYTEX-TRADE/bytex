using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: act.signal's constant is "used when the value input is unconnected". A connected value input that has no value
// on this frame - data.position's unrealized percent while flat, say - is not unconnected: publishing the constant
// there tells every subscriber a number the strategy never computed. ind.math and cond.compare already keep the two
// cases apart.
public sealed class SignalEmptyValueTests
{
    [Fact]
    public void The_constant_is_published_when_the_value_input_is_unconnected()
    {
        List<Signal> signals = Run(valueEdge: "");

        Assert.NotEmpty(signals);
        Assert.All(signals, s => Assert.Equal(7m, s.Value));
    }

    [Fact(Skip = "BUG: #850 - act.signal publishes its constant when a connected value input has no value")]
    public void A_connected_value_input_that_has_no_value_publishes_nothing()
    {
        // The strategy never opens a position, so the unrealized percent wired into the signal never has a value.
        List<Signal> signals = Run(valueEdge: """, { "from": "pos:unrealizedPct", "to": "publish:value" }""");

        Assert.Empty(signals);
    }

    private static List<Signal> Run(string valueEdge)
    {
        string json = $$"""
            {
              "schemaVersion": "2.0",
              "id": "signal-empty-value",
              "name": "Signal empty value",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "fast", "type": "ind.ema", "params": { "period": 5 } },
                { "id": "slow", "type": "ind.ema", "params": { "period": 20 } },
                { "id": "crossUp", "type": "cond.cross", "params": { "direction": "above" } },
                { "id": "pos", "type": "data.position" },
                { "id": "publish", "type": "act.signal", "params": { "name": "pnl", "value": "7" } },
                { "id": "never", "type": "cond.compare", "params": { "op": "gt", "value": 1000000000 } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } },
                { "id": "protect", "type": "risk.exit", "params": { "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": 1 } }, "target": { "unit": "r", "value": 2 } } }
              ],
              "edges": [
                { "from": "bars:bars", "to": "fast:bars" },
                { "from": "bars:bars", "to": "slow:bars" },
                { "from": "fast:value", "to": "crossUp:value" },
                { "from": "slow:value", "to": "crossUp:reference" },
                { "from": "crossUp:out", "to": "publish:trigger" },
                { "from": "bars:close", "to": "never:a" },
                { "from": "never:out", "to": "buy:trigger" },
                { "from": "buy:position", "to": "protect:position" }{{valueEdge}}
              ]
            }
            """;

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "signal-empty-value" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
        });
        engine.AddData(Fixtures.RandomWalkBars(instrument, series, 500).Cast<IData>());
        List<Signal> signals = new();
        engine.TradingRuntime.MessageBus.Subscribe(Topics.Signal("pnl"), o => signals.Add((Signal)o));
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = DocumentJson.Deserialize(json), StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return signals;
    }
}
