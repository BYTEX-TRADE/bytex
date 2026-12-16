using Bytex.Backtest;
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

public sealed class PhaseEdgeResetTests
{
    private static readonly UnixNanos Start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static (BacktestResult Result, DocumentStrategy Strategy) RunCloses(string documentJson, params decimal[] closes)
    {
        StrategyDocument document = DocumentJson.Deserialize(documentJson);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        List<IData> data = new(closes.Length);
        for (int i = 0; i < closes.Length; i++)
        {
            UnixNanos ts = Start.AddNanos((i + 1) * UnixNanos.NanosPerMinute);
            Price p = instrument.MakePrice(closes[i]);
            data.Add(new Bar(series, p, p, p, p, instrument.MakeQuantity(10m), ts, ts));
        }

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "phase-edge" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(data);

        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("PhaseEdge-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return (engine.GetResult(), strategy);
    }

    [Fact]
    public void Phase_scoped_order_and_close_fire_again_when_phases_are_reentered()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "phase-edge-order-close",
              "name": "Phase-scoped entry and close",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "bullish", "type": "cond.compare", "params": { "op": "gt", "value": "100" } },
                { "id": "bearish", "type": "cond.compare", "params": { "op": "lt", "value": "100" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } },
                { "id": "close", "type": "act.close" }
              ],
              "edges": [
                { "from": "bars:close", "to": "bullish:a" },
                { "from": "bars:close", "to": "bearish:a" },
                { "from": "bullish:out", "to": "buy:trigger" },
                { "from": "bearish:out", "to": "close:trigger" }
              ],
              "phases": [
                { "id": "entry", "name": "Entry", "nodes": [ "buy" ], "initial": true },
                { "id": "manage", "name": "Manage", "nodes": [ "close" ] }
              ],
              "transitions": [
                { "from": "entry", "to": "manage", "on": "buy:filled" },
                { "from": "manage", "to": "entry", "on": "close:filled" }
              ]
            }
            """;

        // Bar 0 (105): entry -> buy fills (#1) -> manage.
        // Bar 1 (95): manage -> close fills (#1) -> entry.
        // Bar 2 (105): re-entered entry -> buy must fill (#2) -> manage.
        // Bar 3 (95): re-entered manage -> close must fill (#2) -> entry.
        (BacktestResult result, DocumentStrategy strategy) = RunCloses(json, 105m, 95m, 105m, 95m);

        Assert.Equal(2, result.TotalPositions);
        Assert.All(result.Positions, p => Assert.True(p.TsClosed.HasValue));
        Assert.Equal("entry", strategy.CurrentPhase);
        Assert.Equal(4, strategy.Decisions.Count(d => d.Kind == "transition"));
    }

    [Fact]
    public void Phase_scoped_close_fires_on_first_bar_after_reentering_manage()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "phase-edge-close-only",
              "name": "Phase-scoped close on re-entry",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "lvl", "type": "level.pinned", "params": { "price": "100" } },
                { "id": "crossUp", "type": "cond.cross", "params": { "direction": "above" } },
                { "id": "bearish", "type": "cond.compare", "params": { "op": "lt", "value": "100" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } },
                { "id": "close", "type": "act.close" }
              ],
              "edges": [
                { "from": "bars:close", "to": "crossUp:value" },
                { "from": "lvl:price", "to": "crossUp:reference" },
                { "from": "bars:close", "to": "bearish:a" },
                { "from": "crossUp:out", "to": "buy:trigger" },
                { "from": "bearish:out", "to": "close:trigger" }
              ],
              "phases": [
                { "id": "entry", "name": "Entry", "nodes": [], "initial": true },
                { "id": "manage", "name": "Manage", "nodes": [ "close" ] }
              ],
              "transitions": [
                { "from": "entry", "to": "manage", "on": "buy:filled" },
                { "from": "manage", "to": "entry", "on": "close:filled" }
              ]
            }
            """;

        // Bar 0 (95): primes cross below 100.
        // Bar 1 (105): crossUp -> buy fills (#1) -> manage.
        // Bar 2 (95): manage -> bearish=true -> close fills (#1) -> entry.
        // Bar 3 (105): crossUp -> buy fills (#2) -> manage.
        // Bar 4 (95): first bar back in manage, bearish=true -> close MUST close position #2.
        (BacktestResult result, DocumentStrategy strategy) = RunCloses(json, 95m, 105m, 95m, 105m, 95m);

        Assert.Equal(2, result.TotalPositions);
        Assert.All(result.Positions, p => Assert.True(p.TsClosed.HasValue));
        Assert.Equal("entry", strategy.CurrentPhase);
    }

    [Fact]
    public void Phase_scoped_note_fires_again_on_phase_reentry()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "phase-edge-note",
              "name": "Phase-scoped note on re-entry",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "high", "type": "cond.compare", "params": { "op": "gt", "value": "100" } },
                { "id": "low", "type": "cond.compare", "params": { "op": "lt", "value": "100" } },
                { "id": "note", "type": "act.note", "params": { "message": "fired" } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } }
              ],
              "edges": [
                { "from": "bars:close", "to": "high:a" },
                { "from": "bars:close", "to": "low:a" },
                { "from": "high:out", "to": "note:trigger" },
                { "from": "high:out", "to": "buy:trigger" }
              ],
              "phases": [
                { "id": "active", "name": "Active", "nodes": [ "note" ], "initial": true },
                { "id": "idle", "name": "Idle", "nodes": [] }
              ],
              "transitions": [
                { "from": "active", "to": "idle", "on": "note:done" },
                { "from": "idle", "to": "active", "on": "low:out" }
              ]
            }
            """;

        (_, DocumentStrategy strategy) = RunCloses(json, 105m, 95m, 105m);

        Assert.Equal(2, strategy.Decisions.Count(d => d.NodeId == "note" && d.Kind == "note"));
        Assert.Equal("idle", strategy.CurrentPhase);
    }
}
