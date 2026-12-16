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

// Why: a fired-once document finishes when its first position closes. Entry orders it still had out stayed at the venue
// after the strategy had stopped, and filled into a second position with no stop and nobody running to place one.
public sealed class FiredOnceLeftoverTests
{
    private static string Document(bool repeat, string buy, string nodes, string edges) => $$"""
        {
          "schemaVersion": "2.0",
          "id": "fired-once",
          "name": "One trade and done",
          "repeat": { "enabled": {{(repeat ? "true" : "false")}} },
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "enter", "type": "cond.compare", "params": { "op": "eq", "value": "101" } },
            {{buy}}, {{nodes}}
          ],
          "edges": [ { "from": "bars:close", "to": "enter:a" }, { "from": "enter:out", "to": "buy:trigger" }, {{edges}} ]
        }
        """;

    /// <summary>Buys 1 at each of 100, 95 and 90, with a stop and a target two percent from the first fill.</summary>
    private static string Ladder(bool repeat) => Document(
        repeat,
        """{ "id": "buy", "type": "act.ladder", "params": { "levels": 3, "sizing": { "mode": "fixed", "value": "3" } } }""",
        """
        { "id": "top", "type": "level.pinned", "params": { "price": "100" } },
        { "id": "bottom", "type": "level.pinned", "params": { "price": "90" } },
        { "id": "protect", "type": "risk.exit", "params": {
            "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "2" } }, "target": { "unit": "percent", "value": "2" } } }
        """,
        """{ "from": "top:price", "to": "buy:from" }, { "from": "bottom:price", "to": "buy:to" }, { "from": "buy:position", "to": "protect:position" }""");

    private static ICache Run(string json, params decimal[] closes)
    {
        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "fired-once" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
        });

        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        List<IData> data = [];
        foreach (decimal close in closes)
        {
            ts = ts.AddNanos(candleSeries.Spec.IntervalNanos);
            Price price = instrument.MakePrice(close);
            data.Add(new Bar(candleSeries, price, price, price, price, instrument.MakeQuantity(1_000m), ts, ts));
        }

        engine.AddData(data);
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") }));
        engine.Run();
        return engine.TradingRuntime.Cache;
    }

    [Fact]
    public void A_finished_run_leaves_no_ladder_level_to_fill_after_it()
    {
        // In at 100, out at the target, done. Then the market falls through the two levels that never filled.
        ICache cache = Run(Ladder(repeat: false), 99, 101, 100, 103, 103, 94, 89, 70);

        Assert.True(Assert.Single(cache.Positions()).IsClosed);
        Assert.Equal(2, cache.Orders().Count(o => o.IsBuy && o.Status == OrderStatus.Canceled));
        Assert.Empty(cache.OrdersOpen());
    }

    [Fact]
    public void A_repeating_run_keeps_its_ladder()
    {
        ICache cache = Run(Ladder(repeat: true), 99, 101, 100, 103, 103, 94, 89);

        Assert.Equal(3, cache.Orders().Count(o => o.IsBuy && o.Status == OrderStatus.Filled));
        Assert.Equal(2, cache.Positions().Count);
    }

    [Fact]
    public void A_finished_run_stops_an_order_being_worked_in_pieces()
    {
        // Five pieces a minute apart from 101; the position is closed at 103 with two of them still to go out.
        ICache cache = Run(
            Document(
                repeat: false,
                """{ "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "5" }, "work": { "algorithm": "twap", "horizonMinutes": "5", "intervalMinutes": "1" } } }""",
                """{ "id": "high", "type": "cond.compare", "params": { "op": "gte", "value": "103" } }, { "id": "out", "type": "act.close" }""",
                """{ "from": "bars:close", "to": "high:a" }, { "from": "high:out", "to": "out:trigger" }"""),
            99, 101, 102, 103, 103, 103, 103, 103);

        Assert.True(Assert.Single(cache.Positions()).IsClosed);
        Assert.Equal(3m, cache.Orders().Where(o => o.IsBuy).Sum(o => o.FilledQuantity.Value));
    }

    [Fact]
    public void Completing_the_run_by_hand_takes_the_resting_entry_back_too()
    {
        // A limit buy at 100 that never fills; the run is completed at 103, and only then does the market reach 100.
        ICache cache = Run(
            Document(
                repeat: true,
                """{ "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "limit", "sizing": { "mode": "fixed", "value": "1" } } }""",
                """{ "id": "at", "type": "level.pinned", "params": { "price": "100" } }, { "id": "high", "type": "cond.compare", "params": { "op": "gte", "value": "103" } }, { "id": "done", "type": "flow.completeRun" }""",
                """{ "from": "at:price", "to": "buy:price" }, { "from": "bars:close", "to": "high:a" }, { "from": "high:out", "to": "done:trigger" }"""),
            99, 101, 102, 103, 99, 95);

        Assert.Empty(cache.Positions());
        Assert.Equal(OrderStatus.Canceled, Assert.Single(cache.Orders()).Status);
    }

    [Fact]
    public void Completing_the_run_by_hand_leaves_the_order_that_gets_the_position_out()
    {
        // Bought at 101, a plain limit sell out at 105, and the run completed at 103 with the position still open.
        ICache cache = Run(
            Document(
                repeat: true,
                """{ "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "1" } } }""",
                """
                { "id": "at", "type": "level.pinned", "params": { "price": "105" } },
                { "id": "sell", "type": "act.order", "params": { "side": "sell", "orderType": "limit", "onlyWhenFlat": false, "sizing": { "mode": "fixed", "value": "1" } } },
                { "id": "high", "type": "cond.compare", "params": { "op": "gte", "value": "103" } }, { "id": "done", "type": "flow.completeRun" }
                """,
                """{ "from": "at:price", "to": "sell:price" }, { "from": "buy:filled", "to": "sell:trigger" }, { "from": "bars:close", "to": "high:a" }, { "from": "high:out", "to": "done:trigger" }"""),
            99, 101, 102, 103, 104, 106);

        Assert.True(Assert.Single(cache.Positions()).IsClosed);
    }
}
