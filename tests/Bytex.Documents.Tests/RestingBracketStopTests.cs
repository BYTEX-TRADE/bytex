using System.Globalization;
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

// Why: a bracket's stop is reported as working while its entry is still waiting. The nodes that keep or move "the
// protective stop" have nothing to protect yet, and a stop moved past the waiting entry fires as soon as it fills.
public sealed class RestingBracketStopTests
{
    private const string Trail = """
        { "id": "move", "type": "act.trail", "params": { "distance": { "unit": "percent", "value": "1" } } }
        """;

    private const string TrailEdges = """
        { "from": "signal:out", "to": "move:enable" }, { "from": "bars:close", "to": "move:reference" }
        """;

    private const string MoveStop = """
        { "id": "even", "type": "level.pinned", "params": { "price": "90" } },
        { "id": "later", "type": "cond.compare", "params": { "op": "lt", "value": "100.5" } },
        { "id": "move", "type": "act.moveStop" }
        """;

    private const string MoveStopEdges = """
        { "from": "bars:close", "to": "later:a" }, { "from": "later:out", "to": "move:trigger" },
        { "from": "even:price", "to": "move:price" }
        """;

    [Theory]
    // The trail takes over once the entry has filled: one percent behind that bar's close of 90 is 89.10.
    [InlineData(Trail, TrailEdges, "89.10")]
    // The move was asked for while the entry still waited, so the stop the bracket placed is still there.
    [InlineData(MoveStop, MoveStopEdges, "85")]
    public void A_stop_is_not_moved_while_its_entry_waits(string nodes, string edges, string expected)
    {
        // The entry rests at 90 while the market is at 100, then trades down to 89.
        (ICache cache, Instrument instrument) = Run(nodes, edges,
            [(101, 101, 101, 101), (100, 100, 100, 100), (100, 100, 100, 100), (100, 100, 89, 90)]);

        Position position = Assert.Single(cache.Positions());
        Assert.True(position.IsOpen, "the position was closed by a stop that had been moved above its entry");
        Assert.Equal(90m, position.AvgPxOpen);
        Order stop = Assert.Single(cache.OrdersOpen(marketKey: instrument.Id), o => o.Type == OrderType.StopMarket);
        Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), stop.TriggerPrice?.Value);
    }

    [Fact]
    public void A_trail_does_not_tighten_the_stop_before_there_is_a_position()
    {
        // One percent behind a close of 90.50 is 89.60, which lies between the waiting entry and the bracket's stop.
        (ICache cache, Instrument instrument) = Run(Trail, TrailEdges,
            [(101, 101, 101, 101), (100, 100, 90.5m, 90.5m), (90.5m, 90.5m, 90.5m, 90.5m)]);

        Assert.Empty(cache.Positions());
        Order stop = Assert.Single(cache.OrdersOpen(marketKey: instrument.Id), o => o.Type == OrderType.StopMarket);
        Assert.Equal(85m, stop.TriggerPrice?.Value);
    }

    private static (ICache, Instrument) Run(string nodes, string edges, (decimal Open, decimal High, decimal Low, decimal Close)[] candles)
    {
        string json = $$"""
            {
              "schemaVersion": "2.0", "id": "resting-bracket", "name": "Resting bracket",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "signal", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "entry", "type": "level.pinned", "params": { "price": "90" } },
                { "id": "stop", "type": "level.pinned", "params": { "price": "85" } },
                { "id": "target", "type": "level.pinned", "params": { "price": "110" } },
                { "id": "buy", "type": "act.bracket", "params": { "side": "buy", "sizing": { "mode": "fixed", "value": "1" } } },
                {{nodes}}
              ],
              "edges": [
                { "from": "bars:close", "to": "signal:a" }, { "from": "signal:out", "to": "buy:trigger" },
                { "from": "entry:price", "to": "buy:entry" }, { "from": "stop:price", "to": "buy:stop" },
                { "from": "target:price", "to": "buy:target" },
                {{edges}}
              ],
              "repeat": { "enabled": true }
            }
            """;
        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "resting-bracket" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Margin,
            StartingBalances = [new Money(10_000m, Currencies.USDT)],
        });
        List<IData> data = [];
        int minute = 1;
        foreach ((decimal open, decimal high, decimal low, decimal close) in candles)
        {
            UnixNanos timestamp = UnixNanos.FromSeconds(1_735_689_600 + 60 * minute++);
            data.Add(new Bar(series, instrument.MakePrice(open), instrument.MakePrice(high), instrument.MakePrice(low),
                instrument.MakePrice(close), instrument.MakeQuantity(100m), timestamp, timestamp));
        }

        engine.AddData(data);
        engine.AddStrategy(new DocumentStrategy(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") }));
        engine.Run();
        return (engine.TradingRuntime.Cache, instrument);
    }
}
