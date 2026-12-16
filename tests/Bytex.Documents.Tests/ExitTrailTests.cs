using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: risk.exit trails its stop and promises never to loosen it, and a document can also move the same stop with
// act.moveStop - to the entry once the trade is half an R in profit, the classic breakeven rule. What is pinned here is
// that the trail never takes the stop back from where the other node put it.
public sealed class ExitTrailTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "trail-and-breakeven",
          "name": "Trail the stop, and move it to the entry at half an R",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "fast", "type": "ind.ema", "params": { "period": 10 } },
            { "id": "slow", "type": "ind.ema", "params": { "period": 30 } },
            { "id": "cross", "type": "cond.cross", "params": { "direction": "above" } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": "0.05" }, "onlyWhenFlat": true } },
            { "id": "protect", "type": "risk.exit", "params": {
                "stop": { "anchor": "entry", "offset": { "unit": "percent", "value": "1" } },
                "target": { "unit": "none", "value": "0" },
                "trail": { "enabled": true, "afterR": "0", "to": "percent", "value": "0.8" }
              } },
            { "id": "halfR", "type": "cond.compare", "params": { "op": "gt", "value": "0.5" } },
            { "id": "breakeven", "type": "act.moveStop", "params": { "onlyImprove": true } }
          ],
          "edges": [
            { "from": "bars:bars", "to": "fast:bars" },
            { "from": "bars:bars", "to": "slow:bars" },
            { "from": "fast:value", "to": "cross:value" },
            { "from": "slow:value", "to": "cross:reference" },
            { "from": "cross:out", "to": "buy:trigger" },
            { "from": "buy:position", "to": "protect:position" },
            { "from": "protect:rMultiple", "to": "halfR:a" },
            { "from": "halfR:out", "to": "breakeven:trigger" },
            { "from": "buy:fillPrice", "to": "breakeven:price" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    [Fact]
    public void The_trail_never_takes_back_a_stop_another_node_tightened()
    {
        StrategyDocument document = DocumentJson.Deserialize(Document);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));

        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries candleSeries = Fixtures.MinuteBars(instrument);
        using BacktestEngine engine = new(new BacktestEngineConfig { RunId = "exit-trail" });
        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine.AddData(Fixtures.RandomWalkBars(instrument, candleSeries, 3000).Cast<IData>());
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine.AddStrategy(strategy);
        engine.Run();

        // The premise: the breakeven rule did move stops.
        Assert.Contains(strategy.Decisions, d => d.Kind == "moveStop");

        // Every stop protects a long, so each trigger it is moved to is at or above the one before it.
        List<string> loosened = [];
        foreach (Order stop in engine.TradingRuntime.Cache.Orders().Where(o => o.Tags.Contains("exit:stop")))
        {
            decimal[] triggers = [.. stop.Events.OfType<OrderUpdated>().Where(u => u.TriggerPrice is not null).Select(u => u.TriggerPrice!.Value.Value)];
            for (int i = 1; i < triggers.Length; i++)
            {
                if (triggers[i] < triggers[i - 1])
                {
                    loosened.Add($"{stop.ClientOrderId}: {triggers[i - 1]} -> {triggers[i]}");
                }
            }
        }

        Assert.True(loosened.Count == 0, "stops moved further from the market: " + string.Join(", ", loosened));
    }
}
