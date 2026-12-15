using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class LadderNodeStateTests
{
    private static string Document(decimal from, decimal to) => $$"""
        {
          "schemaVersion": "2.0",
          "id": "ladder-state-test",
          "name": "Ladder state across restart",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "pos", "type": "cond.compare", "params": { "op": "gt", "value": 0 } },
            { "id": "fromPx", "type": "level.pinned", "params": { "price": "{{from}}" } },
            { "id": "toPx", "type": "level.pinned", "params": { "price": "{{to}}" } },
            { "id": "ladder", "type": "act.ladder", "params": {
                "levels": 3,
                "side": "buy",
                "postOnly": false,
                "sizing": { "mode": "fixed", "value": 0.03 }
              } }
          ],
          "edges": [
            { "from": "bars:close", "to": "pos:a" },
            { "from": "pos:out", "to": "ladder:trigger" },
            { "from": "fromPx:price", "to": "ladder:from" },
            { "from": "toPx:price", "to": "ladder:to" }
          ]
        }
        """;

    [Fact]
    public void LadderNode_preserves_filled_count_and_working_orders_across_restart()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        StrategyDocument document = DocumentJson.Deserialize(Document(90m, 100m));
        UnixNanos t0 = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero));

        // First run: bar 1 closes at 105 (submits 3 buy limits at 90, 95, 100), bar 2 trades down to 94 (fills 100 and 95, leaves 90 working).
        using BacktestEngine engine1 = new(new BacktestEngineConfig { RunId = "ladder-before" });
        engine1.AddInstrument(instrument);
        engine1.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine1.AddData(
        [
            new Bar(series, instrument.MakePrice(105m), instrument.MakePrice(106m), instrument.MakePrice(104m), instrument.MakePrice(105m), instrument.MakeQuantity(1m), t0.AddNanos(UnixNanos.NanosPerMinute), t0.AddNanos(UnixNanos.NanosPerMinute)),
            new Bar(series, instrument.MakePrice(105m), instrument.MakePrice(105m), instrument.MakePrice(94m), instrument.MakePrice(98m), instrument.MakeQuantity(1m), t0.AddNanos(2 * UnixNanos.NanosPerMinute), t0.AddNanos(2 * UnixNanos.NanosPerMinute)),
        ]);
        DocumentStrategy before = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine1.AddStrategy(before);
        engine1.Run();

        Assert.Equal(2m, before.LastValues["ladder:filledCount"]);
        Assert.Equal(true, before.LastValues["ladder:working"]);
        IReadOnlyList<Order> openBefore = engine1.TradingRuntime.Cache.OrdersOpen(marketKey: instrument.Id, strategyId: before.StrategyId);
        Assert.Single(openBefore);

        // Second run: restart with saved strategy state and the still-open order in cache, bar 3 closes at 97 (trigger still true).
        // Because the restored ladder still tracks the working order at 90, it must keep filledCount == 2 and NOT submit a duplicate ladder.
        using BacktestEngine engine2 = new(new BacktestEngineConfig
        {
            RunId = "ladder-after",
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Backtest, LoadState = true, SaveState = false },
        });
        engine2.AddInstrument(instrument);
        engine2.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine2.AddData(
        [
            new Bar(series, instrument.MakePrice(98m), instrument.MakePrice(99m), instrument.MakePrice(96m), instrument.MakePrice(97m), instrument.MakeQuantity(1m), t0.AddNanos(3 * UnixNanos.NanosPerMinute), t0.AddNanos(3 * UnixNanos.NanosPerMinute)),
        ]);
        DocumentStrategy restarted = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine2.AddStrategy(restarted);
        engine2.TradingRuntime.Cache.AddOrder(openBefore[0]);
        engine2.TradingRuntime.Cache.SaveRuntimeModuleState(restarted.RuntimeModuleId, before.Save());
        engine2.Run();

        Assert.Equal(2m, restarted.LastValues["ladder:filledCount"]);
        Assert.Equal(true, restarted.LastValues["ladder:working"]);
        Assert.DoesNotContain(restarted.Decisions, d => d.NodeId == "ladder" && d.Kind == "order");
    }
}
