using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

public sealed class Batch1ExitTests
{
    private static NodeHarness Venue()
    {
        NodeHarness harness = new();
        harness.OnSubmit = order => Batch1NodeServices.Accept(harness, order);
        return harness;
    }

    private static void Attach(NodeHarness h, INodeEvaluator exit, Position position) =>
        h.Eval(exit, 0, new() { ["position"] = position.Id });

    private static void RefuseAmend(INodeEvaluator exit, Order order) =>
        ((IOrderEventObserver)exit).OnOrderEvent(new OrderModifyRejected(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, null, "amend refused", Guid.NewGuid(), default, default));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue5725_Refused_initial_stop_triggers_protective_recovery(bool local)
    {
        using NodeHarness h = Venue();
        var position = h.Open(2m, 100m);
        var exit = h.Create("risk.exit");
        h.OnSubmit = order =>
        {
            if (order.Type != OrderType.StopMarket)
            {
                Batch1NodeServices.Accept(h, order);
                return;
            }

            OrderEvent refusal = local
                ? new OrderDenied(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                    "denied", Guid.NewGuid(), default, default)
                : new OrderRejected(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                    new AccountId("SIM-001"), "refused", Guid.NewGuid(), default, default);
            order.Apply(refusal);
            h.Store.UpdateOrder(order);
            ((IOrderEventObserver)exit).OnOrderEvent(refusal);
        };

        var state = h.Eval(exit, 0, new() { ["position"] = position.Id });
        Assert.Equal(1, h.CloseRequests);
        Assert.Equal(false, state["managing"]);
        Assert.False(state.ContainsKey("stop"));
        h.Eval(exit, 1, new() { ["position"] = position.Id });
        Assert.Equal(1, h.CloseRequests);
    }

    [Fact]
    public void RefusedStopAcrossRestartAndTimeLimitSendsOnlyOneClose()
    {
        using NodeHarness h = Venue();
        var position = h.Open(2m, 100m);
        var settings = new { timeStopBars = 2 };
        var exit = h.Create("risk.exit", settings);
        h.OnSubmit = order =>
        {
            if (order.Type != OrderType.StopMarket)
            {
                Batch1NodeServices.Accept(h, order);
                return;
            }

            var denial = new OrderDenied(order.ModuleHostId, order.StrategyId, order.MarketKey,
                order.ClientOrderId, "local restriction", Guid.NewGuid(), default, default);
            order.Apply(denial);
            h.Store.UpdateOrder(order);
            ((IOrderEventObserver)exit).OnOrderEvent(denial);
        };
        Attach(h, exit, position);
        Assert.Equal(1, h.CloseRequests);

        exit = h.Restart(exit, "risk.exit", settings);
        var state = h.Eval(exit, 3, new() { ["position"] = position.Id });
        Assert.Equal(false, state["managing"]);
        Assert.False(state.ContainsKey("stop"));
        Assert.Equal(1, h.CloseRequests);
        Assert.Single(h.Orders);
        h.Change(position, -2m, 98m, exit);
        h.Eval(exit, 4);
        Assert.True(position.IsClosed);
        Assert.Equal(1, h.CloseRequests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_partly_executed_then_canceled_stop_finishes_only_its_remaining_leg(bool restart)
    {
        using NodeHarness h = Venue();
        var services = new Batch1NodeServices(h);
        var position = h.Open(3m, 100m);
        var exit = services.Create("risk.exit", new { target = new { unit = "none" } });
        var stop = CancelPartialStop(h, exit, position);

        if (restart)
        {
            var state = ((IStatefulNode)exit).SaveState();
            exit = services.Create("risk.exit", new { target = new { unit = "none" } });
            ((IStatefulNode)exit).LoadState(state);
        }
        h.Eval(exit, 2, bar: h.Candle(2, 97m));
        h.Eval(exit, 3, bar: h.Candle(3, 96m));

        var residual = Assert.Single(services.Routed, request => request.Order != stop);
        Assert.Equal(position.Id, residual.Position);
        Assert.Equal(OrderType.Market, residual.Order.Type);
        Assert.True(residual.Order.IsReduceOnly);
        Assert.Equal(OrderSide.Sell, residual.Order.Side);
        Assert.Equal(2m, residual.Order.Quantity.Value);
    }

    private static Order CancelPartialStop(NodeHarness h, INodeEvaluator exit, Position position)
    {
        Attach(h, exit, position);
        var stop = Assert.Single(h.Orders);
        var fill = h.Fill(-1m, 98m, position.Id, order: stop);
        stop.Apply(fill);
        h.Store.UpdateOrder(stop);
        ((IOrderEventObserver)exit).OnOrderEvent(fill);
        h.Change(position, -1m, 98m, exit);
        Assert.Single(h.Orders);
        h.Cancel(exit, stop);
        return stop;
    }

    [Theory]
    [InlineData(OrderStatus.Submitted, true)]
    [InlineData(OrderStatus.Accepted, true)]
    [InlineData(OrderStatus.Submitted, false)]
    [InlineData(OrderStatus.Accepted, false)]
    public void Resume_adopts_a_working_stop_reduction_only_on_the_remaining_leg(OrderStatus status, bool sameLeg)
    {
        using NodeHarness h = Venue();
        var services = new Batch1NodeServices(h);
        var position = h.Open(3m, 100m);
        var settings = new { target = new { unit = "none" }, timeStopBars = 2 };
        var exit = services.Create("risk.exit", settings);
        CancelPartialStop(h, exit, position);
        var state = ((IStatefulNode)exit).SaveState();

        var reduction = h.OrderFactory.Market(h.Market.Id, OrderSide.Sell, position.Quantity,
            reduceOnly: true, tags: ["exit:stop", "node:probe"]);
        h.Store.AddOrder(reduction, sameLeg ? position.Id : h.Open(2m, 101m).Id);
        reduction.Apply(new OrderSubmitted(reduction.ModuleHostId, reduction.StrategyId, reduction.MarketKey,
            reduction.ClientOrderId, position.AccountId, Guid.Empty, default, default));
        h.Store.UpdateOrder(reduction);
        if (status == OrderStatus.Accepted) { Batch1NodeServices.Accept(h, reduction); }

        var restored = services.Create("risk.exit", settings);
        ((IStatefulNode)restored).LoadState(state);
        h.Eval(restored, 2, bar: h.Candle(2, 97m));
        h.Eval(restored, 3, bar: h.Candle(3, 96m));

        Assert.Equal(sameLeg ? 1 : 2, services.Routed.Count);
        var expected = sameLeg ? reduction : services.Routed[^1].Order;
        Assert.Equal(expected.ClientOrderId.Value, ((IStatefulNode)restored).SaveState().GetProperty("stopOrder").GetString());
        Assert.Equal(position.Id, services.Routed[^1].Position);
        Assert.Empty(h.Canceled);
        Assert.Equal(0, h.CloseRequests);
    }

    [Fact]
    public void Issue3821_Protective_orders_are_routed_to_the_selected_hedge_leg()
    {
        using NodeHarness h = Venue();
        var services = new Batch1NodeServices(h);
        var other = h.Open(-2m, 101m);
        var chosen = h.Open(1m, 100m);
        Attach(h, services.Create("risk.exit"), chosen);

        Assert.Equal(2, services.Routed.Count);
        Assert.All(services.Routed, route =>
        {
            Assert.Equal(chosen.Id, route.Position);
            Assert.True(route.Order.IsReduceOnly);
            Assert.Equal(chosen.Quantity, route.Order.Quantity);
        });
        var (stop, targetPosition) = services.Routed[0];
        var fill = h.Fill(-stop.Quantity.Value, stop.TriggerPrice!.Value.Value, targetPosition, order: stop);
        var matched = Assert.IsType<Position>(h.Cache.Position(targetPosition));
        stop.Apply(fill);
        matched.Apply(fill);
        h.Store.UpdateOrder(stop);
        h.Store.UpdatePosition(matched);
        Assert.True(chosen.IsClosed);
        Assert.Equal(-2m, other.SignedQuantity);
        Assert.Same(other, Assert.Single(h.Cache.PositionsOpen(marketKey: chosen.MarketKey)));
    }

    [Fact]
    public void Issue4214_Restart_cancels_the_surviving_order_for_an_offline_close()
    {
        using NodeHarness h = Venue();
        var position = h.Open(1m, 100m);
        var exit = h.Create("risk.exit");
        Attach(h, exit, position);
        var restored = h.Restart(exit, "risk.exit");
        h.Cancel(exit, h.Orders[1]);
        h.Change(position, -1m, 98m);
        h.Eval(restored, 4);
        Assert.Same(h.Orders[0], Assert.Single(h.Canceled));
    }

    [Fact]
    public void Issue4281_An_outstanding_time_stop_is_not_sent_again_on_restore()
    {
        using NodeHarness h = Venue();
        var position = h.Open(1m, 100m);
        var config = new { timeStopBars = 2 };
        var exit = h.Create("risk.exit", config);
        Attach(h, exit, position);
        h.Eval(exit, 2);
        Assert.Equal(1, h.CloseRequests);
        h.Eval(h.Restart(exit, "risk.exit", config), 3);
        Assert.Equal(1, h.CloseRequests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue5463_Replacement_after_scale_in_uses_new_price_and_size(bool stop)
    {
        using NodeHarness h = Venue();
        var p = h.Open(1m, 100m);
        var exit = h.Create("risk.exit", new { anchor = "averageEntry", stop = new { anchor = "percent", offset = new { value = 5m } } });
        Attach(h, exit, p);
        Order old = h.Orders[stop ? 0 : 1];
        h.Change(p, 1m, 120m, exit);
        var amend = Assert.Single(h.Modified, item => item.Order == old);
        RefuseAmend(exit, old);
        Order replacement = h.Orders[^1];
        Assert.Equal(amend.Trigger ?? amend.Price, replacement.TriggerPrice ?? replacement.Price);
        Assert.Equal(p.Quantity, replacement.Quantity);
    }

    [Fact]
    public void Issue5464_Refused_trailing_change_can_retry_the_same_price()
    {
        using NodeHarness h = Venue();
        var p = h.Open(1m, 100m);
        var exit = h.Create("risk.exit", new { trail = new { to = "breakeven", afterR = 1m } });
        Attach(h, exit, p);
        var stop = h.Orders[0];
        h.Eval(exit, 1, bar: h.Candle(1, 105m));
        RefuseAmend(exit, stop);
        var next = h.Eval(exit, 2, bar: h.Candle(2, 105m));
        Assert.Equal(2, h.Modified.Count);
        Assert.Equal(h.Modified[0].Trigger, h.Modified[1].Trigger);
        Assert.Equal(stop.TriggerPrice!.Value.Value, next["stop"]);
    }

    [Fact]
    public void Issue5728_Synchronous_stop_fill_during_resize_preserves_the_flat_position()
    {
        using NodeHarness h = Venue();
        var services = new Batch1NodeServices(h);
        var p = h.Open(1m, 100m);
        var exit = services.Create("risk.exit");
        Attach(h, exit, p);
        var stop = h.Orders[0];
        services.WhenModified = order =>
        {
            if (order != stop)
            {
                return;
            }
            services.WhenModified = null;
            h.Execute(exit, order, 1m, 97m);
            h.Change(p, -p.Quantity.Value, 97m, exit);
        };
        h.Change(p, 1m, 101m, exit);
        var state = h.Eval(exit, 2);
        Assert.True(p.IsClosed);
        Assert.Equal(false, state["managing"]);
        Assert.DoesNotContain(h.Orders, o => o.Quantity.IsZero);
    }

    [Fact]
    public void Issue5910_Position_close_cancels_protection_without_another_phase_frame()
    {
        using NodeHarness h = Venue();
        var p = h.Open(1m, 100m);
        var exit = h.Create("risk.exit");
        Attach(h, exit, p);
        h.Change(p, -1m, 101m, exit);
        Assert.Equal(h.Orders, h.Canceled);
    }

    [Fact]
    public void Issue5930_A_missing_level_during_scale_in_preserves_the_working_target()
    {
        using NodeHarness h = Venue();
        var p = h.Open(1m, 100m);
        var exit = h.Create("risk.exit", new { anchor = "averageEntry", target = new { unit = "level" } });
        h.Eval(exit, 0, new() { ["position"] = p.Id, ["targetLevel"] = 130m });
        Order target = h.Orders[1];
        h.Eval(exit, 1, new() { ["position"] = p.Id, ["targetLevel"] = null });
        h.Change(p, 1m, 110m, exit);
        Assert.DoesNotContain(target, h.Canceled);
        Assert.Contains(h.Modified, m => m.Order == target && m.Quantity == p.Quantity && m.Price == target.Price);
        h.Eval(exit, 2, new() { ["position"] = p.Id, ["targetLevel"] = 145m });
        Assert.Contains(h.Modified, m => m.Order == target && m.Price?.Value == 145m);
    }

    [Fact]
    public void Issue6007_A_stop_only_restart_leaves_an_unrelated_scale_out_alone()
    {
        using NodeHarness h = Venue();
        var p = h.Open(3m, 100m);
        var settings = new { target = new { unit = "none" } };
        var exit = h.Create("risk.exit", settings);
        Attach(h, exit, p);
        var partial = h.OrderFactory.Limit(h.Market.Id, OrderSide.Sell, h.Market.MakeQuantity(1m), h.Market.MakePrice(120m), reduceOnly: true);
        h.SubmitOrder(partial);
        var resumed = h.Restart(exit, "risk.exit", settings);
        h.Eval(resumed, 3);
        h.Change(p, 1m, 105m, resumed);
        Assert.DoesNotContain(h.Modified, amend => amend.Order == partial);
        Assert.DoesNotContain(partial, h.Canceled);
    }
}
