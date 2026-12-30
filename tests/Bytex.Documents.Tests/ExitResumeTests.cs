using System.Text;
using System.Text.Json;
using Bytex.Backtest;
using Bytex.Core.Caching;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Timing;
using Bytex.Core.Trading;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

// Why: when risk.exit restarts with a saved managed position, Resume must only adopt a position that was already open
// before the restart. If the prior position closed while stopped or before the first post-restart evaluation (for
// example, its resting take-profit filled on the first bar's price range), a new position opened at the same clock
// timestamp must not inherit the closed position's stale stop/target orders.
public sealed class ExitResumeTests
{
    private static readonly Instrument Spot = Fixtures.BtcUsdt();
    private static readonly CandleSeries MinuteBars = Fixtures.MinuteBars(Spot);
    private static readonly StrategyId StratId = new("Doc-Resume");
    private static readonly UnixNanos T0 = new(1_735_689_600_000_000_000L);

    private static Bar BarAt(long minute, decimal open, decimal high, decimal low, decimal close)
    {
        UnixNanos ts = new(T0.Value + minute * 60_000_000_000L);
        return new(MinuteBars, Spot.MakePrice(open), Spot.MakePrice(high), Spot.MakePrice(low), Spot.MakePrice(close), Spot.MakeQuantity(100m), ts, ts);
    }

    private static string Document(decimal stopPercent = 20m, decimal targetPercent = 10m) => $$"""
        {
          "schemaVersion": "2.0",
          "id": "exit-resume-regression",
          "name": "Exit resume regression",
          "instruments": [ { "ref": "primary", "marketKey": "bx-market:v2/SIM/BTCUSDT" } ],
          "candleSeriesDefinitions": [ { "ref": "main", "instrument": "primary", "step": 1, "aggregation": "minute", "priceType": "last", "source": "provider" } ],
          "parameters": [],
          "nodes": [
            { "id": "b", "type": "data.bars", "params": { "candleSeries": "main" } },
            { "id": "gt", "type": "cond.compare", "params": { "op": "gt", "value": 99 } },
            { "id": "buy", "type": "act.order", "params": { "side": "buy", "orderType": "market", "sizing": { "mode": "fixed", "value": 1 }, "onlyWhenFlat": true } },
            { "id": "exit", "type": "risk.exit", "params": {
                "stop": { "anchor": "percent", "offset": { "unit": "percent", "value": "{{stopPercent}}" } },
                "target": { "unit": "percent", "value": "{{targetPercent}}" },
                "trail": { "enabled": false }
              } }
          ],
          "edges": [
            { "from": "b:close", "to": "gt:a" },
            { "from": "gt:out", "to": "buy:trigger" },
            { "from": "buy:position", "to": "exit:position" }
          ],
          "repeat": { "enabled": true }
        }
        """;

    private static DocumentStrategy CreateStrategy(string json)
    {
        StrategyDocument document = DocumentJson.Deserialize(json);
        ValidationReport report = new DocumentValidator().Validate(document);
        Assert.True(report.IsValid, string.Join("; ", report.Findings.Select(f => f.Code + " " + f.Message)));
        return new DocumentStrategy(new DocumentStrategyConfig { Document = document, StrategyId = StratId });
    }

    private static SimulatedVenueConfig MarginVenue() => new()
    {
        Venue = Fixtures.Sim,
        AccountType = AccountType.Margin,
        OmsType = OmsType.Netting,
        DefaultLeverage = 10m,
        StartingBalances = [new Money(100_000m, Currencies.USDT)],
    };

    private static IDictionary<string, byte[]> SavedExitState(string managedId, decimal entry, decimal stop, decimal target, string? stopOrder = null, string? targetOrder = null)
    {
        string json = JsonSerializer.Serialize(new
        {
            phase = (string?)null,
            index = 1L,
            hadPosition = true,
            nodes = new Dictionary<string, object>
            {
                ["exit"] = new
                {
                    managed = managedId,
                    entry,
                    risk = Math.Abs(entry - stop),
                    stop,
                    target,
                    stopOrder,
                    targetOrder,
                    openedAt = 0L,
                    trailing = false,
                },
            },
        });
        return new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["document"] = Encoding.UTF8.GetBytes(json) };
    }

    [Fact]
    public void Resume_does_not_adopt_new_position_opened_at_restart_timestamp_when_prior_position_closed_while_stopped()
    {
        using BacktestEngine engine = new();
        engine.AddInstrument(Spot);
        engine.AddVenue(MarginVenue());
        engine.AddData([BarAt(2, 150m, 151m, 149m, 150m)]);
        DocumentStrategy strategy = CreateStrategy(Document(stopPercent: 10m, targetPercent: 20m));
        engine.AddStrategy(strategy);

        IDictionary<string, byte[]> saved = SavedExitState("OLD-POS-1", entry: 100.5m, stop: 90.45m, target: 120.6m);
        engine.TradingRuntime.Cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, saved);
        strategy.Load();
        engine.Run();

        Assert.Contains(strategy.Decisions, d => d.Kind == "exit" && d.Message.Contains("closed while the strategy was stopped", StringComparison.Ordinal));
        Assert.DoesNotContain(strategy.Decisions, d => d.Kind == "exit" && d.Message.Contains("resumed protecting", StringComparison.Ordinal));

        Order stop = Assert.Single(engine.TradingRuntime.Cache.OrdersOpen(Spot.Venue), o => o.Type == OrderType.StopMarket);
        Order target = Assert.Single(engine.TradingRuntime.Cache.OrdersOpen(Spot.Venue), o => o.Type == OrderType.Limit);
        Assert.Equal(Spot.MakePrice(135.45m), stop.TriggerPrice);
        Assert.Equal(Spot.MakePrice(180.60m), target.Price);
    }

    [Fact]
    public void Resume_does_not_hijack_new_position_when_prior_position_closes_on_first_bar_after_restart()
    {
        using BacktestEngine engine = new();
        engine.AddInstrument(Spot);
        SimulatedExchange exchange = engine.AddVenue(MarginVenue());
        engine.AddData([BarAt(2, 100m, 112m, 99m, 111m)]);
        DocumentStrategy strategy = CreateStrategy(Document(stopPercent: 20m, targetPercent: 10m));
        engine.AddStrategy(strategy);

        TestClock seedClock = new(new UnixNanos(T0.Value + 60_000_000_000L));
        ModuleHostId hostId = engine.TradingRuntime.ModuleHost.ModuleHostId;
        OrderFactory factory = new(hostId, StratId, seedClock);
        AccountId accountId = exchange.AccountId;
        PositionId oldPositionId = new("bx-market:v2/SIM/BTCUSDT-Doc-Resume");

        MarketOrder oldEntry = factory.Market(Spot.Id, OrderSide.Buy, Spot.MakeQuantity(1m));
        OrderFilled oldFill = new(hostId, StratId, Spot.Id, oldEntry.ClientOrderId, new VenueOrderId("V-OLD-1"), accountId,
            new TradeId("T-OLD-1"), oldPositionId, OrderSide.Buy, OrderType.Market, Spot.MakeQuantity(1m), Spot.MakePrice(100.50m),
            Currencies.USDT, Money.Zero(Currencies.USDT), LiquiditySide.Taker, Guid.NewGuid(), seedClock.Timestamp, seedClock.Timestamp);
        Position oldPosition = new(Spot, oldFill);

        StopMarketOrder oldStop = factory.StopMarket(Spot.Id, OrderSide.Sell, Spot.MakeQuantity(1m), Spot.MakePrice(80.40m), reduceOnly: true, tags: ["exit:stop", "node:exit"]);
        oldStop.Apply(new OrderSubmitted(hostId, StratId, Spot.Id, oldStop.ClientOrderId, accountId, Guid.NewGuid(), seedClock.Timestamp, seedClock.Timestamp));
        oldStop.Apply(new OrderAccepted(hostId, StratId, Spot.Id, oldStop.ClientOrderId, new VenueOrderId("V-OLD-2"), accountId, Guid.NewGuid(), seedClock.Timestamp, seedClock.Timestamp));

        LimitOrder oldTarget = factory.Limit(Spot.Id, OrderSide.Sell, Spot.MakeQuantity(1m), Spot.MakePrice(110.55m), reduceOnly: true, tags: ["exit:target", "node:exit"]);
        oldTarget.Apply(new OrderSubmitted(hostId, StratId, Spot.Id, oldTarget.ClientOrderId, accountId, Guid.NewGuid(), seedClock.Timestamp, seedClock.Timestamp));
        oldTarget.Apply(new OrderAccepted(hostId, StratId, Spot.Id, oldTarget.ClientOrderId, new VenueOrderId("V-OLD-3"), accountId, Guid.NewGuid(), seedClock.Timestamp, seedClock.Timestamp));

        Cache cache = (Cache)engine.TradingRuntime.Cache;
        cache.AddPosition(oldPosition);
        cache.AddOrder(oldStop, oldPositionId);
        cache.AddOrder(oldTarget, oldPositionId);
        exchange.RestorePosition(Spot.Id, 1m, 100.50m);
        exchange.RestoreOrder(oldStop, oldStop.VenueOrderId!.Value);
        exchange.RestoreOrder(oldTarget, oldTarget.VenueOrderId!.Value);

        IDictionary<string, byte[]> saved = SavedExitState(oldPositionId.Value, entry: 100.50m, stop: 80.40m, target: 110.55m,
            stopOrder: oldStop.ClientOrderId.Value, targetOrder: oldTarget.ClientOrderId.Value);
        cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, saved);
        strategy.Load();
        engine.Run();

        // Expected: oldTarget closes oldPosition @ 110.55, then buy opens a new position @ 111.50 protected by fresh exits.
        // Bug: ExitNode.Resume adopted the new position and placed a stale target sell @ 110.55, immediately filling @ 111.00.
        Assert.DoesNotContain(strategy.Decisions, d => d.Kind == "exit" && d.Message.Contains("resumed protecting", StringComparison.Ordinal));
        Position newPosition = Assert.Single(cache.PositionsOpen(marketKey: Spot.Id, strategyId: StratId));
        Assert.Equal(111.50m, newPosition.AvgPxOpen);

        Order newStop = Assert.Single(cache.OrdersOpen(Spot.Venue), o => o.Type == OrderType.StopMarket);
        Order newTarget = Assert.Single(cache.OrdersOpen(Spot.Venue), o => o.Type == OrderType.Limit);
        Assert.Equal(Spot.MakePrice(89.20m), newStop.TriggerPrice);
        Assert.Equal(Spot.MakePrice(122.65m), newTarget.Price);
        Assert.Equal(OrderStatus.Canceled, cache.Order(oldStop.ClientOrderId)!.Status);
    }

    [Fact]
    public void Resume_prefers_saved_managed_position_id_over_another_preexisting_open_position()
    {
        using NodeHarness h = new();
        h.OnSubmit = order =>
        {
            order.Apply(new OrderAccepted(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                new VenueOrderId("ack-" + order.ClientOrderId.Value), new AccountId("SIM-001"), Guid.NewGuid(), default, default));
            h.Store.UpdateOrder(order);
        };

        Position other = h.Open(1m, 95m, minute: 0);
        Position managed = h.Open(1m, 100m, minute: 1);
        INodeEvaluator exit = h.Create("risk.exit", new { stop = new { anchor = "percent", offset = new { value = 10m } }, target = new { unit = "percent", value = 20m } });
        h.Eval(exit, 1, new() { ["position"] = managed.Id });

        Order managedStop = h.Orders[0];
        Order managedTarget = h.Orders[1];
        exit = h.Restart(exit, "risk.exit", new { stop = new { anchor = "percent", offset = new { value = 10m } }, target = new { unit = "percent", value = 20m } });

        IReadOnlyDictionary<string, object?> result = h.Eval(exit, 2);
        Assert.Equal(true, result["managing"]);
        Assert.Equal(90m, result["stop"]);
        Assert.Equal(120m, result["target"]);
        Assert.NotEqual(other.Id, managed.Id);
        Assert.Equal(2, h.Orders.Count);
        Assert.Equal(managedStop.ClientOrderId, h.Orders[0].ClientOrderId);
        Assert.Equal(managedTarget.ClientOrderId, h.Orders[1].ClientOrderId);

        h.Change(other, -1m, 95m, exit, minute: 2);
        IReadOnlyDictionary<string, object?> afterOtherClosed = h.Eval(exit, 3);
        Assert.Equal(true, afterOtherClosed["managing"]);
        Assert.Equal(false, afterOtherClosed["closed"]);
        Assert.Empty(h.Canceled);
    }

    [Fact]
    public void Resume_still_adopts_preexisting_open_position_and_replaces_missing_stop()
    {
        using BacktestEngine engine = new();
        engine.AddInstrument(Spot);
        SimulatedExchange exchange = engine.AddVenue(MarginVenue());
        engine.AddData([BarAt(2, 100m, 101m, 99m, 100m)]);
        DocumentStrategy strategy = CreateStrategy(Document(stopPercent: 10m, targetPercent: 20m));
        engine.AddStrategy(strategy);

        TestClock seedClock = new(new UnixNanos(T0.Value + 60_000_000_000L));
        ModuleHostId hostId = engine.TradingRuntime.ModuleHost.ModuleHostId;
        OrderFactory factory = new(hostId, StratId, seedClock);
        AccountId accountId = exchange.AccountId;
        PositionId oldPositionId = new("bx-market:v2/SIM/BTCUSDT-Doc-Resume");

        MarketOrder oldEntry = factory.Market(Spot.Id, OrderSide.Buy, Spot.MakeQuantity(1m));
        OrderFilled oldFill = new(hostId, StratId, Spot.Id, oldEntry.ClientOrderId, new VenueOrderId("V-OLD-1"), accountId,
            new TradeId("T-OLD-1"), oldPositionId, OrderSide.Buy, OrderType.Market, Spot.MakeQuantity(1m), Spot.MakePrice(100.50m),
            Currencies.USDT, Money.Zero(Currencies.USDT), LiquiditySide.Taker, Guid.NewGuid(), seedClock.Timestamp, seedClock.Timestamp);
        Position oldPosition = new(Spot, oldFill);

        Cache cache = (Cache)engine.TradingRuntime.Cache;
        cache.AddPosition(oldPosition);
        exchange.RestorePosition(Spot.Id, 1m, 100.50m);

        IDictionary<string, byte[]> saved = SavedExitState(oldPositionId.Value, entry: 100.50m, stop: 90.45m, target: 120.60m);
        cache.SaveRuntimeModuleState(strategy.RuntimeModuleId, saved);
        strategy.Load();
        engine.Run();

        Assert.Contains(strategy.Decisions, d => d.Kind == "exit" && d.Message.Contains("resumed protecting", StringComparison.Ordinal));
        Order stop = Assert.Single(cache.OrdersOpen(Spot.Venue), o => o.Type == OrderType.StopMarket);
        Order target = Assert.Single(cache.OrdersOpen(Spot.Venue), o => o.Type == OrderType.Limit);
        Assert.Equal(Spot.MakePrice(90.45m), stop.TriggerPrice);
        Assert.Equal(Spot.MakePrice(120.60m), target.Price);
    }
}
