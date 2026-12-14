using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: pattern and condition nodes emit Bool, whereas flow.delay and cond.time.afterBars require Pulse.
// flow.pulse bridges that gap on rising edges so any condition or pattern can be time-boxed without
// re-arming on every bar the condition stays true.
public sealed class FlowPulseTests
{
    private static (DocumentStrategy Strategy, List<Bar> Bars) RunWithBars(string json, params decimal[] closes)
    {
        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "flow-pulse-test" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });

        List<Bar> bars = new(closes.Length);
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        long interval = series.Spec.IntervalNanos;
        foreach (decimal close in closes)
        {
            ts = ts.AddNanos(interval);
            bars.Add(new Bar(
                series,
                instrument.MakePrice(close),
                instrument.MakePrice(close + 1m),
                instrument.MakePrice(close - 1m),
                instrument.MakePrice(close),
                instrument.MakeQuantity(1m),
                ts,
                ts));
        }

        engine.AddData(bars.Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig
        {
            Document = document,
            StrategyId = new StrategyId("FlowPulse-001"),
        }, NodeCatalog.Default);
        engine.AddStrategy(strategy);
        engine.Run();

        return (strategy, bars);
    }

    [Fact]
    public void Flow_pulse_bridges_pattern_bool_to_flow_delay_and_fires_once_per_rising_edge()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "pulse-delay-pattern",
              "name": "Pattern through flow.pulse into flow.delay",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "above", "type": "cond.compare", "params": { "op": "gt", "value": 100 } },
                { "id": "pulse", "type": "flow.pulse" },
                { "id": "delayed", "type": "flow.delay", "params": { "bars": 2 } },
                { "id": "count", "type": "flow.counter", "params": { "target": 1 } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } },
                { "id": "closer", "type": "act.close" }
              ],
              "edges": [
                { "from": "bars:close", "to": "above:a" },
                { "from": "above:out", "to": "pulse:in" },
                { "from": "pulse:out", "to": "delayed:in" },
                { "from": "delayed:out", "to": "count:increment" },
                { "from": "delayed:out", "to": "buy:trigger" },
                { "from": "pulse:out", "to": "closer:trigger" }
              ]
            }
            """;

        // Bar 0: 99 (false), Bar 1: 105 (rises -> pulse, delayed to bar 3),
        // Bar 2: 106 (stays true -> no pulse), Bar 3: 107 (delayed pulse fires -> count = 1).
        (DocumentStrategy strategy, _) = RunWithBars(json, 99m, 105m, 106m, 107m);

        Assert.Equal(1m, strategy.LastValues["count:count"]);
        Assert.Equal(true, strategy.LastValues["delayed:out"]);
        Assert.Equal(false, strategy.LastValues["pulse:out"]);
    }

    [Fact]
    public void Flow_pulse_bridges_bool_to_cond_time_afterBars_without_resetting_while_true()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "pulse-after-bars",
              "name": "Condition through flow.pulse into cond.time.afterBars",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "above", "type": "cond.compare", "params": { "op": "gt", "value": 100 } },
                { "id": "pulse", "type": "flow.pulse" },
                { "id": "after", "type": "cond.time.afterBars", "params": { "bars": 2 } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } },
                { "id": "closer", "type": "act.close" }
              ],
              "edges": [
                { "from": "bars:close", "to": "above:a" },
                { "from": "above:out", "to": "pulse:in" },
                { "from": "pulse:out", "to": "after:since" },
                { "from": "after:out", "to": "buy:trigger" },
                { "from": "pulse:out", "to": "closer:trigger" }
              ]
            }
            """;

        // Bar 0: 99 (false), Bar 1: 105 (pulse -> since=1, elapsed=0),
        // Bar 2: 106 (stays true -> no pulse, elapsed=1), Bar 3: 107 (stays true -> no pulse, elapsed=2 >= 2).
        (DocumentStrategy strategy, _) = RunWithBars(json, 99m, 105m, 106m, 107m);

        Assert.Equal(2m, strategy.LastValues["after:elapsed"]);
        Assert.Equal(true, strategy.LastValues["after:out"]);
    }

    [Fact]
    public void Flow_pulse_emits_again_on_each_subsequent_false_to_true_transition()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "pulse-rearms",
              "name": "flow.pulse re-arms after false",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "above", "type": "cond.compare", "params": { "op": "gt", "value": 100 } },
                { "id": "pulse", "type": "flow.pulse" },
                { "id": "count", "type": "flow.counter", "params": { "target": 2 } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" }, "onlyWhenFlat": true } },
                { "id": "closer", "type": "act.close" }
              ],
              "edges": [
                { "from": "bars:close", "to": "above:a" },
                { "from": "above:out", "to": "pulse:in" },
                { "from": "pulse:out", "to": "count:increment" },
                { "from": "pulse:out", "to": "buy:trigger" },
                { "from": "above:out", "to": "closer:trigger" }
              ]
            }
            """;

        // Transitions: false (99) -> true (105, pulse 1) -> true (106) -> false (98) -> true (105, pulse 2).
        (DocumentStrategy strategy, _) = RunWithBars(json, 99m, 105m, 106m, 98m, 105m);

        Assert.Equal(2m, strategy.LastValues["count:count"]);
        Assert.Equal(true, strategy.LastValues["count:reached"]);
        Assert.Equal(true, strategy.LastValues["pulse:out"]);
    }
}
