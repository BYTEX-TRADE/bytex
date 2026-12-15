using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.TradingRuntime;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Xunit;

namespace Bytex.Documents.Tests;

public sealed class ScaleOutNodeStateTests
{
    private const string Document = """
        {
          "schemaVersion": "2.0",
          "id": "scale-out-state-test",
          "name": "ScaleOut state across restart",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "nodes": [
            { "id": "bars", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "pos", "type": "cond.compare", "params": { "op": "gt", "value": 0 } },
            { "id": "once", "type": "cond.once", "params": { "resetOnPhaseEntry": false } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 0.1 } } },
            { "id": "scale", "type": "act.scaleOut", "params": { "fraction": 50 } }
          ],
          "edges": [
            { "from": "bars:close", "to": "pos:a" },
            { "from": "pos:out", "to": "once:in" },
            { "from": "once:out", "to": "buy:trigger" },
            { "from": "buy:filled", "to": "scale:trigger" }
          ]
        }
        """;

    [Fact]
    public void ScaleOutNode_preserves_tracked_order_and_observes_post_restart_fill()
    {
        Instrument instrument = Fixtures.BtcUsdt();
        CandleSeries series = Fixtures.MinuteBars(instrument);
        StrategyDocument document = DocumentJson.Deserialize(Document);
        UnixNanos t0 = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero));

        using BacktestEngine engine1 = new(new BacktestEngineConfig { RunId = "scaleout-before" });
        engine1.AddInstrument(instrument);
        engine1.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        engine1.AddData(
        [
            new Bar(series, instrument.MakePrice(100m), instrument.MakePrice(101m), instrument.MakePrice(99m), instrument.MakePrice(100m), instrument.MakeQuantity(1m), t0.AddNanos(UnixNanos.NanosPerMinute), t0.AddNanos(UnixNanos.NanosPerMinute)),
            new Bar(series, instrument.MakePrice(100m), instrument.MakePrice(101m), instrument.MakePrice(99m), instrument.MakePrice(100m), instrument.MakeQuantity(1m), t0.AddNanos(2 * UnixNanos.NanosPerMinute), t0.AddNanos(2 * UnixNanos.NanosPerMinute)),
        ]);
        DocumentStrategy before = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine1.AddStrategy(before);
        engine1.Run();

        Order scaleOrder = Assert.Single(engine1.TradingRuntime.Cache.Orders(marketKey: instrument.Id, strategyId: before.StrategyId), o => o.Tags.Contains("node:scale"));
        IDictionary<string, byte[]> saved = before.Save();
        string raw = System.Text.Encoding.UTF8.GetString(saved["document"]);
        Assert.Contains("\"scale\":", raw, StringComparison.Ordinal);
        Assert.Contains(scaleOrder.ClientOrderId.Value, raw, StringComparison.Ordinal);

        // Restart with saved state, publish an OrderFilled for the restored scale-out order, and verify scale:filled fires.
        using BacktestEngine engine2 = new(new BacktestEngineConfig
        {
            RunId = "scaleout-after",
            TradingRuntime = new TradingRuntimeConfig { Environment = TradingEnvironment.Backtest, LoadState = true, SaveState = false },
        });
        engine2.AddInstrument(instrument);
        engine2.AddVenue(new SimulatedVenueConfig
        {
            Venue = Fixtures.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(1_000_000m, Currencies.USDT), new Money(10m, Currencies.BTC)],
        });
        DocumentStrategy restarted = new(new DocumentStrategyConfig { Document = document, StrategyId = new StrategyId("Doc-001") });
        engine2.AddStrategy(restarted);
        engine2.TradingRuntime.Cache.SaveRuntimeModuleState(restarted.RuntimeModuleId, saved);
        engine2.TradingRuntime.Start();
        UnixNanos fillTs = t0.AddNanos(3 * UnixNanos.NanosPerMinute);
        engine2.TradingRuntime.MessageBus.Publish(Topics.OrderEvents(restarted.StrategyId), new OrderFilled(
            restarted.ModuleHostId,
            restarted.StrategyId,
            instrument.Id,
            scaleOrder.ClientOrderId,
            new VenueOrderId("V-SCALE-1"),
            new AccountId("SIM-CASH"),
            new TradeId("T-SCALE-1"),
            null,
            OrderSide.Sell,
            OrderType.Market,
            instrument.MakeQuantity(0.05m),
            instrument.MakePrice(100m),
            Currencies.USDT,
            new Money(0m, Currencies.USDT),
            LiquiditySide.Taker,
            Guid.NewGuid(),
            fillTs,
            fillTs));
        engine2.TradingRuntime.MessageBus.Publish(Topics.Bars(series), new Bar(series, instrument.MakePrice(100m), instrument.MakePrice(101m), instrument.MakePrice(99m), instrument.MakePrice(100m), instrument.MakeQuantity(1m), fillTs, fillTs));

        Assert.Equal(true, restarted.LastValues["scale:filled"]);
        engine2.TradingRuntime.Stop();
    }
}
