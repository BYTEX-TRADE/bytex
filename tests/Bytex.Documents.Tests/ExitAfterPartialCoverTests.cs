using Bytex.Backtest;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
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

// Why: risk.exit resizes its stop and its target once per bar, so a safety order that fills inside a bar is not covered
// yet when the same bar runs on to the stop. The stop then closes the first fill only, and the node, whose stop was
// filled and gone, left the rest of the position with no stop for the rest of the run.
public sealed class ExitAfterPartialCoverTests
{
    // Buys 1 at 100 with a safety order for 1 more at 98, a stop at 96 and a target at 103.
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "safety-order-and-stop",
          "name": "One safety order, one stop",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "enter", "type": "cond.compare", "params": { "op": "eq", "value": "100" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "1" } } },
            { "id": "safety", "type": "act.dca", "params": { "count": 1, "firstStep": { "unit": "percent", "value": "2" }, "firstSize": "1" } },
            { "id": "protect", "type": "risk.exit", "params": {
                "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "4" } },
                "target": { "unit": "percent", "value": "3" },
                "trail": { "enabled": false } } }
          ],
          "edges": [
            { "from": "bars:close", "to": "enter:a" },
            { "from": "enter:out", "to": "buy:trigger" },
            { "from": "buy:filled", "to": "safety:trigger" },
            { "from": "buy:position", "to": "safety:position" },
            { "from": "buy:position", "to": "protect:position" }
          ]
        }
        """;

    private static ICache Run(params (decimal Open, decimal High, decimal Low, decimal Close)[] prices)
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "exit-partial-cover" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT)],
        });

        UnixNanos ts = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        List<IData> data = [];
        foreach ((decimal open, decimal high, decimal low, decimal close) in prices)
        {
            ts = ts.AddNanos(candleSeries.Spec.IntervalNanos);
            data.Add(new Bar(candleSeries, instrument.MakePrice(open), instrument.MakePrice(high), instrument.MakePrice(low), instrument.MakePrice(close), instrument.MakeQuantity(1_000m), ts, ts));
        }

        engine.AddData(data);
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") }));
        engine.Run();

        // What every case rests on: both buys went in, at 100 and at 98, before the exit under test.
        Assert.Equal([100m, 98m], engine.TradingRuntime.Cache.Orders().Where(o => o.IsBuy && o.Status == OrderStatus.Filled).Select(o => o.AvgPx!.Value));
        return engine.TradingRuntime.Cache;
    }

    [Fact]
    public void What_a_stop_left_open_is_closed_when_the_price_is_past_the_stop()
    {
        // The second bar fills the safety order at 98 and then the stop at 96, and closes at 95, past the stop.
        ICache cache = Run((99, 99, 99, 99), (99, 100, 99, 100), (100, 100, 95, 95), (95, 95, 80, 80), (80, 80, 60, 60));

        Position position = Assert.Single(cache.Positions());
        Assert.True(position.IsClosed, $"{position.Quantity} bought at {position.AvgPxOpen} is still open with no stop, and the price is 60");

        // One closed by the stop at 96, the other at the close of the bar that went through it: (96 + 95) / 2.
        Assert.Equal(95.5m, position.AvgPxClose);
        Assert.Empty(cache.OrdersOpen());
    }

    [Fact]
    public void What_a_stop_left_open_gets_a_stop_again_when_the_price_is_back_on_its_side()
    {
        ICache cache = Run((99, 99, 99, 99), (99, 100, 99, 100), (100, 100, 95, 97), (97, 97, 97, 97));

        Position position = Assert.Single(cache.PositionsOpen());
        Order stop = Assert.Single(cache.OrdersOpen(), o => o.Tags.Contains("exit:stop"));
        Assert.Equal(1m, position.Quantity.Value);
        Assert.Equal(96m, stop.TriggerPrice!.Value.Value);
        Assert.Equal(position.Quantity, stop.Quantity);
        Assert.True(stop.IsReduceOnly);
    }

    [Fact]
    public void What_a_target_left_open_is_taken_at_the_target_too()
    {
        // Down to the safety order at 98 first, then up through the target at 103, where the bar closes.
        ICache cache = Run((99, 99, 99, 99), (99, 100, 99, 100), (100, 104, 97.5m, 103.5m), (103.5m, 103.5m, 103.5m, 103.5m), (100.5m, 100.5m, 100.5m, 100.5m));

        Position position = Assert.Single(cache.Positions());
        Assert.True(position.IsClosed, $"{position.Quantity} bought at {position.AvgPxOpen} stayed open after the target was reached");
        Assert.True(position.AvgPxClose >= 103m, $"closed at {position.AvgPxClose}, below the target");
        Assert.Empty(cache.OrdersOpen());
    }
}
