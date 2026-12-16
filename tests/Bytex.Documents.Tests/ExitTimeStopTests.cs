using Bytex.Backtest;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class ExitTimeStopTests
{
    private static readonly UnixNanos Start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static (DocumentStrategy Strategy, ICache Cache, Instrument Instrument) RunFlat(string documentJson, int bars)
    {
        StrategyDocument document = DocumentJson.Deserialize(documentJson);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        List<IData> data = new(bars);
        for (int i = 1; i <= bars; i++)
        {
            UnixNanos ts = Start.AddNanos(i * UnixNanos.NanosPerMinute);
            Price p = instrument.MakePrice(100m);
            data.Add(new Bar(series, p, p, p, p, instrument.MakeQuantity(10m), ts, ts));
        }

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "exit-timestop" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(data);

        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("ExitTs-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return (strategy, engine.TradingRuntime.Cache, instrument);
    }

    [Fact]
    public void TimeStop_releases_on_same_bar_cancels_exit_orders_and_fires_closed_once()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "exit-timestop-global",
              "name": "Time stop releases cleanly",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "always", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "once", "type": "cond.once" },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } },
                { "id": "exit", "type": "risk.exit", "params": {
                    "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "10" } },
                    "target": { "unit": "r", "value": "2" },
                    "trail": { "enabled": false },
                    "timeStopBars": 3
                  } }
              ],
              "edges": [
                { "from": "bars:close", "to": "always:a" },
                { "from": "always:out", "to": "once:in" },
                { "from": "once:out", "to": "buy:trigger" },
                { "from": "buy:position", "to": "exit:position" }
              ]
            }
            """;

        // Bar 0 opens & attaches (_openedAt = 0); Bar 3 triggers timeStopBars = 3 (index 3 - 0 >= 3).
        (DocumentStrategy onTimeStopBar, ICache cacheAtBar3, Instrument instrument) = RunFlat(json, bars: 4);
        Assert.Empty(cacheAtBar3.PositionsOpen(marketKey: instrument.Id, strategyId: onTimeStopBar.StrategyId));
        Assert.False((bool)onTimeStopBar.LastValues["exit:managing"]!);
        Assert.True((bool)onTimeStopBar.LastValues["exit:closed"]!);
        Assert.False(onTimeStopBar.LastValues.ContainsKey("exit:stop"));
        Assert.False(onTimeStopBar.LastValues.ContainsKey("exit:target"));
        Assert.Empty(cacheAtBar3.OrdersOpen(marketKey: instrument.Id, strategyId: onTimeStopBar.StrategyId));

        // Bar 4 (one bar after time stop): closed pulse must NOT fire a second time.
        (DocumentStrategy nextBar, ICache cacheAtBar4, _) = RunFlat(json, bars: 5);
        Assert.False((bool)nextBar.LastValues["exit:closed"]!);
        Assert.False((bool)nextBar.LastValues["exit:managing"]!);
        Assert.Empty(cacheAtBar4.OrdersOpen(marketKey: instrument.Id, strategyId: nextBar.StrategyId));
    }

    [Fact]
    public void Phase_scoped_exit_cancels_protective_orders_when_timeStop_exits_phase()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "exit-timestop-phase",
              "name": "Phase-scoped time stop cancels orders",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "always", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "once", "type": "cond.once", "params": { "resetOnPhaseEntry": false } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } },
                { "id": "exit", "type": "risk.exit", "params": {
                    "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "10" } },
                    "target": { "unit": "r", "value": "2" },
                    "trail": { "enabled": false },
                    "timeStopBars": 2
                  } }
              ],
              "edges": [
                { "from": "bars:close", "to": "always:a" },
                { "from": "always:out", "to": "once:in" },
                { "from": "once:out", "to": "buy:trigger" },
                { "from": "buy:position", "to": "exit:position" }
              ],
              "phases": [
                { "id": "entry", "name": "Entry", "nodes": [ "once" ], "initial": true },
                { "id": "manage", "name": "Manage", "nodes": [ "exit" ] }
              ],
              "transitions": [
                { "from": "entry", "to": "manage", "on": "buy:filled" },
                { "from": "manage", "to": "entry", "on": "exit:closed" }
              ]
            }
            """;

        // Bar 0: buy fills -> entry -> manage.
        // Bar 1: exit attaches in manage (_openedAt = 1).
        // Bar 3: timeStopBars = 2 closes position -> exit:closed -> manage -> entry.
        // Bar 4: back in entry phase, flat — protective stop and target orders must already be cancelled.
        (DocumentStrategy strategy, ICache cache, Instrument instrument) = RunFlat(json, bars: 5);
        Assert.Equal("entry", strategy.CurrentPhase);
        Assert.Empty(cache.PositionsOpen(marketKey: instrument.Id, strategyId: strategy.StrategyId));
        Assert.Empty(cache.OrdersOpen(marketKey: instrument.Id, strategyId: strategy.StrategyId));
    }
}
