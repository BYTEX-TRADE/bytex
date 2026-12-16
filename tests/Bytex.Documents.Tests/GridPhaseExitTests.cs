using Bytex.Backtest;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class GridPhaseExitTests
{
    private static readonly UnixNanos Start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static (BacktestResult Result, DocumentStrategy Strategy, ICache Cache, Instrument Instrument) RunBars(
        string documentJson,
        IReadOnlyList<(decimal Open, decimal High, decimal Low, decimal Close)> bars)
    {
        StrategyDocument document = DocumentJson.Deserialize(documentJson);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        List<IData> data = new(bars.Count);
        for (int i = 0; i < bars.Count; i++)
        {
            UnixNanos ts = Start.AddNanos((i + 1) * UnixNanos.NanosPerMinute);
            (decimal o, decimal h, decimal l, decimal c) = bars[i];
            data.Add(new Bar(series, instrument.MakePrice(o), instrument.MakePrice(h), instrument.MakePrice(l), instrument.MakePrice(c), instrument.MakeQuantity(10m), ts, ts));
        }

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "grid-phase" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(data);

        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("GridPhase-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return (engine.GetResult(), strategy, engine.TradingRuntime.Cache, instrument);
    }

    [Fact]
    public void Grid_disarms_and_cancels_resting_orders_when_its_phase_exits()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "grid-phase-exit",
              "name": "Grid disarms on phase exit",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "on", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "breakout", "type": "cond.compare", "params": { "op": "gt", "value": "105" } },
                { "id": "lo", "type": "level.pinned", "params": { "price": "90" } },
                { "id": "hi", "type": "level.pinned", "params": { "price": "98" } },
                { "id": "grid", "type": "act.grid", "params": {
                    "levels": 3,
                    "profitPerGrid": "1",
                    "sizePerLevel": "0.01",
                    "side": "buy",
                    "postOnly": false
                  } }
              ],
              "edges": [
                { "from": "bars:close", "to": "on:a" },
                { "from": "bars:close", "to": "breakout:a" },
                { "from": "on:out", "to": "grid:enable" },
                { "from": "lo:price", "to": "grid:from" },
                { "from": "hi:price", "to": "grid:to" }
              ],
              "phases": [
                { "id": "range", "name": "Range", "nodes": [ "grid" ], "initial": true },
                { "id": "trend", "name": "Trend", "nodes": [] }
              ],
              "transitions": [
                { "from": "range", "to": "trend", "on": "breakout:out" }
              ]
            }
            """;

        // Bar 0 (100): arms buy limits at 90, 94, 98.
        // Bar 1 (110): breakout fires -> exits range phase into trend phase (resting orders must be cancelled).
        // Bar 2 (92, low 88): plunges through 98, 94, 90 while in trend phase — must NOT fill any cancelled grid orders.
        (BacktestResult result, DocumentStrategy strategy, ICache cache, Instrument instrument) = RunBars(json, [
            (100m, 101m, 99m, 100m),
            (105m, 111m, 104m, 110m),
            (108m, 108m, 88m, 92m),
        ]);

        Assert.Equal("trend", strategy.CurrentPhase);
        Assert.Empty(cache.OrdersOpen(marketKey: instrument.Id, strategyId: strategy.StrategyId));
        Assert.Empty(result.Fills);
        Assert.Empty(result.Positions);
        Assert.Contains(strategy.Decisions, d => d.NodeId == "grid" && d.Kind == "cancel");
    }

    [Fact]
    public void Grid_rearms_at_current_range_when_phase_is_reentered()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "grid-phase-reenter",
              "name": "Grid rearms on phase reentry",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "on", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "leave", "type": "cond.compare", "params": { "op": "eq", "value": "110" } },
                { "id": "back", "type": "cond.compare", "params": { "op": "gt", "value": "195" } },
                { "id": "lo", "type": "ind.math", "params": { "op": "multiply", "value": "0.90" } },
                { "id": "hi", "type": "ind.math", "params": { "op": "multiply", "value": "0.95" } },
                { "id": "grid", "type": "act.grid", "params": {
                    "levels": 2,
                    "profitPerGrid": "1",
                    "sizePerLevel": "0.01",
                    "side": "buy",
                    "postOnly": false
                  } }
              ],
              "edges": [
                { "from": "bars:close", "to": "on:a" },
                { "from": "bars:close", "to": "leave:a" },
                { "from": "bars:close", "to": "back:a" },
                { "from": "bars:close", "to": "lo:a" },
                { "from": "bars:close", "to": "hi:a" },
                { "from": "on:out", "to": "grid:enable" },
                { "from": "lo:value", "to": "grid:from" },
                { "from": "hi:value", "to": "grid:to" }
              ],
              "phases": [
                { "id": "range", "name": "Range", "nodes": [ "grid", "leave" ], "initial": true },
                { "id": "trend", "name": "Trend", "nodes": [ "back" ] }
              ],
              "transitions": [
                { "from": "range", "to": "trend", "on": "leave:out" },
                { "from": "trend", "to": "range", "on": "back:out" }
              ]
            }
            """;

        // Bar 0 (100): arms at 90 and 95 in range.
        // Bar 1 (110): leave fires -> range -> trend (must cancel 90 and 95).
        // Bar 2 (200): back fires -> trend -> range.
        // Bar 3 (200): grid evaluates back in range -> must arm at 180 and 190 (NOT stale 90 and 95).
        (_, DocumentStrategy strategy, ICache cache, Instrument instrument) = RunBars(json, [
            (100m, 100m, 100m, 100m),
            (110m, 110m, 110m, 110m),
            (200m, 200m, 200m, 200m),
            (200m, 200m, 200m, 200m),
        ]);

        Assert.Equal("range", strategy.CurrentPhase);
        IReadOnlyList<Order> placed = cache.Orders(marketKey: instrument.Id, strategyId: strategy.StrategyId);
        decimal[] placedPrices = placed.Select(o => o.Price!.Value.Value).OrderBy(p => p).ToArray();
        Assert.Equal([90m, 95m, 180m, 190m], placedPrices);
        Assert.Equal(2, strategy.Decisions.Count(d => d.NodeId == "grid" && d.Kind == "order" && d.Message.StartsWith("grid armed:", StringComparison.Ordinal)));
    }
}
