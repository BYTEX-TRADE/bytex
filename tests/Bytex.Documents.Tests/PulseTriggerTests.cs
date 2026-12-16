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

public sealed class PulseTriggerTests
{
    private static readonly UnixNanos Start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

    private static (BacktestResult Result, DocumentStrategy Strategy) RunScripted(string documentJson, int bars)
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

        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "pulse-trigger" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(data);

        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Pulse-001") });
        engine.AddStrategy(strategy);
        engine.Run();
        return (engine.GetResult(), strategy);
    }

    [Fact]
    public void Counter_counts_every_consecutive_bar_pulse()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "pulse-counter",
              "name": "Consecutive pulse counter",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "tick", "type": "flow.timer", "params": { "everyBars": 1, "fireImmediately": true } },
                { "id": "cnt", "type": "flow.counter", "params": { "target": 3 } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } }
              ],
              "edges": [
                { "from": "tick:tick", "to": "cnt:increment" },
                { "from": "cnt:reached", "to": "buy:trigger" }
              ]
            }
            """;

        (BacktestResult result, DocumentStrategy strategy) = RunScripted(json, bars: 5);

        Assert.Equal(5m, (decimal)strategy.LastValues["cnt:count"]!);
        Assert.True((bool)strategy.LastValues["cnt:reached"]!);
        Assert.Equal(1, result.TotalOrders);
    }

    [Fact]
    public void Action_order_and_fill_counter_fire_on_consecutive_pulses()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "pulse-order",
              "name": "Consecutive pulse order",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "tick", "type": "flow.timer", "params": { "everyBars": 1, "fireImmediately": true } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "onlyWhenFlat": false, "sizing": { "mode": "fixed", "value": "0.01" } } },
                { "id": "fills", "type": "flow.counter", "params": { "target": 3 } }
              ],
              "edges": [
                { "from": "tick:tick", "to": "buy:trigger" },
                { "from": "buy:filled", "to": "fills:increment" }
              ]
            }
            """;

        (BacktestResult result, DocumentStrategy strategy) = RunScripted(json, bars: 4);

        Assert.Equal(4, result.TotalOrders);
        Assert.Equal(4m, (decimal)strategy.LastValues["fills:count"]!);
        Assert.True((bool)strategy.LastValues["fills:reached"]!);
    }

    [Fact]
    public void Pulse_triggers_every_bar_while_sustained_bool_remains_rising_edge_only()
    {
        const string json = """
            {
              "schemaVersion": "2.0",
              "id": "pulse-vs-bool",
              "name": "Pulse vs sustained bool",
              "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
              "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
              "nodes": [
                { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
                { "id": "tick", "type": "flow.timer", "params": { "everyBars": 1, "fireImmediately": true } },
                { "id": "always", "type": "cond.compare", "params": { "op": "gt", "value": "0" } },
                { "id": "pulseNote", "type": "act.note", "params": { "message": "pulse" } },
                { "id": "boolNote", "type": "act.note", "params": { "message": "bool" } },
                { "id": "boolCnt", "type": "flow.counter", "params": { "target": 3 } },
                { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.01" } } }
              ],
              "edges": [
                { "from": "bars:close", "to": "always:a" },
                { "from": "tick:tick", "to": "pulseNote:trigger" },
                { "from": "always:out", "to": "boolNote:trigger" },
                { "from": "always:out", "to": "boolCnt:increment" },
                { "from": "always:out", "to": "buy:trigger" }
              ]
            }
            """;

        (_, DocumentStrategy strategy) = RunScripted(json, bars: 4);

        Assert.Equal(4, strategy.Decisions.Count(d => d.NodeId == "pulseNote" && d.Kind == "note"));
        Assert.Equal(1, strategy.Decisions.Count(d => d.NodeId == "boolNote" && d.Kind == "note"));
        Assert.Equal(1m, (decimal)strategy.LastValues["boolCnt:count"]!);
    }
}
