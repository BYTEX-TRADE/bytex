using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

public sealed class Review42RiskTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue3070_Strategy_daily_loss_cannot_be_tripped_or_masked_by_another_owner(bool otherLoss)
    {
        using NodeHarness h = new();
        var gate = h.Create("risk.dailyLoss", new { limit = 5m });
        h.Eval(gate, 0);
        var other = h.Open(1m, 100m, gate, new StrategyId("OTHER-001"));
        h.Change(other, -1m, otherLoss ? 80m : 120m, gate);
        var otherResult = h.Eval(gate, 1);
        Assert.Equal(0m, otherResult["todayPnl"]);
        Assert.Equal(true, otherResult["ok"]);
        var own = h.Open(1m, 100m, gate, minute: 2);
        own.Apply(h.Fill(-1m, 96m, own.Id, 3) with { Commission = new Money(1m, h.Market.SettlementCurrency) });
        h.Store.UpdatePosition(own);
        var after = h.Eval(gate, 3);
        Assert.Equal(-5m, after["todayPnl"]);
        Assert.Equal(false, after["ok"]);
        var restored = h.Restart(gate, "risk.dailyLoss", new { limit = 5m });
        Assert.Equal(-5m, h.Eval(restored, 4)["todayPnl"]);
        Assert.Equal(0m, h.Eval(restored, 1440)["todayPnl"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue5920_Refused_stop_and_denied_emergency_close_reprotect_the_owned_position_once(bool restart)
    {
        using NodeHarness h = new();
        Batch1NodeServices services = new(h);
        var position = h.Open(2m, 100m);
        var exit = services.Create("risk.exit");
        bool halted = true;
        h.OnSubmit = order =>
        {
            if (!halted)
            {
                Batch1NodeServices.Accept(h, order);
                return;
            }
            var denial = new OrderDenied(order.ModuleHostId, order.StrategyId, order.MarketKey,
                order.ClientOrderId, "TRADING_HALTED", Guid.NewGuid(), default, default);
            order.Apply(denial);
            h.Store.UpdateOrder(order);
            ((IOrderEventObserver)exit).OnOrderEvent(denial);
        };
        var first = h.Eval(exit, 0, new() { ["position"] = position.Id });
        Assert.False((bool)first["managing"]!);
        Assert.Equal(new[] { OrderType.StopMarket, OrderType.Market }, h.Orders.Select(o => o.Type));
        if (restart)
        {
            var state = ((IStatefulNode)exit).SaveState();
            exit = services.Create("risk.exit");
            ((IStatefulNode)exit).LoadState(state);
        }
        halted = false;
        Assert.Equal(true, h.Eval(exit, 1, new() { ["position"] = position.Id })["managing"]);
        h.Eval(exit, 2, new() { ["position"] = position.Id });
        var openStop = Assert.Single(h.Orders, o => o.Type == OrderType.StopMarket && o.IsOpen);
        Assert.Equal(position.Quantity, openStop.Quantity);
        Assert.All(services.Routed, route =>
        {
            Assert.Equal(position.Id, route.Position);
            Assert.True(route.Order.IsReduceOnly);
        });
    }

    [Fact]
    public void Issue5920_Working_emergency_close_is_not_submitted_again_or_competed_with()
    {
        using NodeHarness h = new();
        Batch1NodeServices services = new(h);
        var position = h.Open(1m, 100m);
        var exit = services.Create("risk.exit");
        h.OnSubmit = order =>
        {
            if (order.Type != OrderType.StopMarket)
            {
                Batch1NodeServices.Accept(h, order);
                return;
            }
            var denial = new OrderDenied(order.ModuleHostId, order.StrategyId, order.MarketKey,
                order.ClientOrderId, "denied", Guid.NewGuid(), default, default);
            order.Apply(denial);
            h.Store.UpdateOrder(order);
            ((IOrderEventObserver)exit).OnOrderEvent(denial);
        };
        for (int i = 0; i < 4; i++) { h.Eval(exit, i, new() { ["position"] = position.Id }); }
        var working = Assert.Single(h.Orders, o => o.IsOpen);
        Assert.Equal(OrderType.Market, working.Type);
        Assert.Equal(2, h.Orders.Count);
    }
}

public partial class DocumentFrameTests
{
    [Fact]
    public void Issue5920_Real_policy_denials_during_a_halt_do_not_leave_the_position_unprotected_on_resume()
    {
        using BacktestEngine engine = Engine();
        using NodeHarness market = new();
        var graph = Document(
            [Node("clock", "flow.timer", new { everyBars = 100, fireImmediately = true }),
             Node("protect", "risk.exit")],
            [Wire("clock:tick", "buy:trigger"), Wire("buy:position", "protect:position")]);
        var strategy = new DocumentStrategy(new DocumentStrategyConfig { Document = graph, WarmupBars = 0 });
        engine.AddStrategy(strategy);
        engine.AddData(Enumerable.Range(1, 6).Select(i => (IData)market.Candle(i, 100m)));
        var runtime = engine.TradingRuntime;
        List<string> denials = [];
        runtime.MessageBus.Subscribe(Topics.AllOrderEvents, message =>
        {
            if (message is OrderFilled { IsBuy: true }) { runtime.OrderPolicy.SetTradingState(TradingState.Halted); }
            if (message is OrderDenied denial)
            {
                denials.Add(denial.Reason);
                if (denials.Count == 2) { runtime.OrderPolicy.SetTradingState(TradingState.Active); }
            }
        });
        engine.Run();
        Assert.Equal(new[] { "TRADING_HALTED", "TRADING_HALTED" }, denials);
        var position = Assert.Single(runtime.Cache.PositionsOpen());
        var guard = Assert.Single(runtime.Cache.OrdersOpen(), o => o.Type == OrderType.StopMarket);
        Assert.True(guard.IsReduceOnly);
        Assert.Equal(position.Quantity, guard.Quantity);
    }
}
