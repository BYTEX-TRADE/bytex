using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class TrailAndExitReplacementTests
{
    private static readonly StrategyId _strategy = new("Doc-001");

    private static Bar MakeBar(Instrument instrument, CandleSeries series, int minute, decimal open, decimal high, decimal low, decimal close)
    {
        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero))
            .AddNanos(minute * series.Spec.IntervalNanos);
        return new Bar(
            series,
            instrument.MakePrice(open),
            instrument.MakePrice(high),
            instrument.MakePrice(low),
            instrument.MakePrice(close),
            instrument.MakeQuantity(10m),
            ts,
            ts);
    }

    private static (DocumentStrategy Strategy, BacktestEngine Engine) RunBars(string documentJson, IEnumerable<IData> data, bool refusesAmends = false)
    {
        StrategyDocument document = DocumentJson.Deserialize(documentJson);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        BacktestEngine engine = new(new BacktestEngineConfig { RunId = "trail-exit-test" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
            RefusesOrderAmends = refusesAmends,
        });
        engine.AddData(data);

        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = _strategy });
        engine.AddStrategy(strategy);
        engine.Run();
        return (strategy, engine);
    }

    [Fact]
    public void RiskExit_atr_trail_does_not_move_stop_to_close_when_atr_is_absent()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "exit-missing-atr-trail",
              "name": "Exit ATR trail without ATR input",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "once", "type": "flow.timer", "params": { "everyBars": 100, "fireImmediately": true } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.1" }, "onlyWhenFlat": true } },
                { "id": "protect", "type": "risk.exit", "params": {
                    "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "1" } },
                    "target": { "unit": "none", "value": "0" },
                    "trail": { "enabled": true, "afterR": "0.5", "to": "atr", "value": "2" }
                  } }
              ],
              "edges": [
                { "from": "once:tick", "to": "buy:trigger" },
                { "from": "buy:position", "to": "protect:position" }
              ]
            }
            """;

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        IData[] data =
        [
            MakeBar(instrument, series, 1, 100m, 100.5m, 99.5m, 100m),
            MakeBar(instrument, series, 2, 100m, 102.5m, 100m, 102m),
            MakeBar(instrument, series, 3, 102m, 102.5m, 101.5m, 102m),
        ];

        (DocumentStrategy strategy, BacktestEngine engine) = RunBars(json, data);
        using BacktestEngine _ = engine;

        Assert.DoesNotContain(strategy.Decisions, d => d.Kind == "trail");
        Position open = Assert.Single(engine.TradingRuntime.Cache.PositionsOpen(marketKey: instrument.Id, strategyId: _strategy));
        Order stop = Assert.Single(engine.TradingRuntime.Cache.OrdersOpen(marketKey: instrument.Id, strategyId: _strategy), o => o.Tags.Contains("exit:stop"));
        Assert.Equal(99m, stop.TriggerPrice!.Value.Value);
        Assert.Equal(0.1m, open.Quantity.Value);
    }

    [Fact]
    public void ActTrail_atr_distance_does_not_move_stop_to_reference_when_atr_is_absent()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "act-trail-missing-atr",
              "name": "Action trail ATR without ATR input",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "once", "type": "flow.timer", "params": { "everyBars": 100, "fireImmediately": true } },
                { "id": "always", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.1" }, "onlyWhenFlat": true } },
                { "id": "protect", "type": "risk.exit", "params": {
                    "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "1" } },
                    "target": { "unit": "none", "value": "0" },
                    "trail": { "enabled": false }
                  } },
                { "id": "trail", "type": "act.trail", "params": {
                    "distance": { "unit": "atr", "value": "2" }
                  } }
              ],
              "edges": [
                { "from": "bars:close", "to": "always:a" },
                { "from": "once:tick", "to": "buy:trigger" },
                { "from": "buy:position", "to": "protect:position" },
                { "from": "always:out", "to": "trail:enable" },
                { "from": "bars:close", "to": "trail:reference" }
              ]
            }
            """;

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        IData[] data =
        [
            MakeBar(instrument, series, 1, 100m, 100.5m, 99.5m, 100m),
            MakeBar(instrument, series, 2, 100m, 102.5m, 100m, 102m),
            MakeBar(instrument, series, 3, 102m, 102.5m, 101.5m, 102m),
        ];

        (DocumentStrategy strategy, BacktestEngine engine) = RunBars(json, data);
        using BacktestEngine _ = engine;

        Assert.DoesNotContain(strategy.Decisions, d => d.Kind == "trail");
        Assert.Equal(false, strategy.LastValues["trail:moved"]);
        Assert.Equal(99m, (decimal)strategy.LastValues["trail:stopPrice"]!);
        Order stop = Assert.Single(engine.TradingRuntime.Cache.OrdersOpen(marketKey: instrument.Id, strategyId: _strategy), o => o.Tags.Contains("exit:stop"));
        Assert.Equal(99m, stop.TriggerPrice!.Value.Value);
    }

    [Fact]
    public void RiskExit_replacement_order_after_partial_fill_uses_remaining_position_quantity()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "exit-replace-partial-fill",
              "name": "Exit replacement after partial fill and scale-in",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "clock", "type": "flow.timer", "params": { "everyBars": 2, "fireImmediately": true } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.1" }, "onlyWhenFlat": false } },
                { "id": "protect", "type": "risk.exit", "params": {
                    "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "10" } },
                    "target": { "unit": "percent", "value": "10" },
                    "trail": { "enabled": false }
                  } }
              ],
              "edges": [
                { "from": "clock:tick", "to": "buy:trigger" },
                { "from": "buy:position", "to": "protect:position" }
              ]
            }
            """;

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        UnixNanos t0 = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        long interval = series.Spec.IntervalNanos;

        // Bar 1 (t1): buy 0.1 at 100 -> stop at 90 (0.1), target sell limit at 110 (0.1).
        // Quote (t1 + 30s): bid at 110 for 0.04 -> partially fills 0.04 of the 0.10 target (position becomes 0.06, target FilledQuantity = 0.04, Leaves = 0.06).
        // Bar 2 (t2): close at 105 (no trigger).
        // Bar 3 (t3): buy another 0.1 at 105 -> position becomes 0.16; Resize requests target quantity 0.20 (0.04 filled + 0.16 open),
        // venue refuses amend, so ReplaceUndersizedExit submits a brand-new replacement target limit order.
        // That new replacement order has FilledQuantity = 0 and MUST be sized to 0.16 (position.Quantity), NOT 0.20!
        UnixNanos quoteTs = t0.AddNanos(interval + (interval / 2));
        IData[] data =
        [
            MakeBar(instrument, series, 1, 100m, 101m, 99m, 100m),
            new QuoteTick(instrument.Id, instrument.MakePrice(110m), instrument.MakePrice(111m), instrument.MakeQuantity(0.04m), instrument.MakeQuantity(1m), quoteTs, quoteTs),
            MakeBar(instrument, series, 2, 105m, 106m, 104m, 105m),
            MakeBar(instrument, series, 3, 105m, 106m, 104m, 105m),
        ];

        (DocumentStrategy _, BacktestEngine engine) = RunBars(json, data, refusesAmends: true);
        using BacktestEngine disposable = engine;

        Position open = Assert.Single(engine.TradingRuntime.Cache.PositionsOpen(marketKey: instrument.Id, strategyId: _strategy));
        Assert.Equal(0.16m, open.Quantity.Value);

        IReadOnlyList<Order> targets = [.. engine.TradingRuntime.Cache.Orders(marketKey: instrument.Id, strategyId: _strategy).Where(o => o.Tags.Contains("exit:target"))];
        Assert.True(targets.Count >= 2, $"expected original target + replacement target, got {targets.Count}");
        Assert.Equal(0.04m, targets[0].FilledQuantity.Value);

        Order replacement = targets[^1];
        Assert.Equal(open.Quantity.Value, replacement.Quantity.Value);
    }

    [Fact]
    public void RiskExit_and_ActTrail_still_trail_normally_once_atr_is_available()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "exit-with-atr-trail",
              "name": "Exit ATR trail with ATR input",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "atr", "type": "ind.atr", "params": { "period": 1 } },
                { "id": "once", "type": "flow.timer", "params": { "everyBars": 100, "fireImmediately": true } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.1" }, "onlyWhenFlat": true } },
                { "id": "protect", "type": "risk.exit", "params": {
                    "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "1" } },
                    "target": { "unit": "none", "value": "0" },
                    "trail": { "enabled": true, "afterR": "0.5", "to": "atr", "value": "1" }
                  } }
              ],
              "edges": [
                { "from": "bars:bars", "to": "atr:bars" },
                { "from": "once:tick", "to": "buy:trigger" },
                { "from": "buy:position", "to": "protect:position" },
                { "from": "atr:value", "to": "protect:atr" }
              ]
            }
            """;

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        // Bar 1: TR = 1 -> ATR = 1. Buy 0.1 at 100, initial stop 99.
        // Bar 2: close 103, high 103.5, low 102.5 -> TR = 3.5 (103.5 - 100), ATR(1) = 3.5 -> candidate = 103 - 3.5 = 99.5 > 99 -> stop trails to 99.5.
        IData[] data =
        [
            MakeBar(instrument, series, 1, 100m, 100.5m, 99.5m, 100m),
            MakeBar(instrument, series, 2, 102.5m, 103.5m, 102.5m, 103m),
        ];

        (DocumentStrategy strategy, BacktestEngine engine) = RunBars(json, data);
        using BacktestEngine disposable = engine;

        Assert.Contains(strategy.Decisions, d => d.Kind == "trail" && d.NodeId == "protect");
        Order stop = Assert.Single(engine.TradingRuntime.Cache.OrdersOpen(marketKey: instrument.Id, strategyId: _strategy), o => o.Tags.Contains("exit:stop"));
        Assert.Equal(99.5m, stop.TriggerPrice!.Value.Value);
    }
}
