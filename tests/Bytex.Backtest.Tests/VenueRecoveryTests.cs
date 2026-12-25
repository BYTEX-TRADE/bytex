using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class VenueRecoveryTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_published_trailing_tick_is_executable_on_touch(bool ratchet)
    {
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        sim.Quote(1000, ratchet ? 100m : 100.1m, 100.2m)
            .At(1400, s => order = s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Sell,
                sim.Qty(1m), 100m, TrailingOffsetType.BasisPoints)))
            .Quote(2000, 100.1m, 100.2m)
            .Quote(3000, 99.1m, 99.2m).Run();

        Assert.Equal(sim.Px(99.1m), order!.TriggerPrice);
        Assert.Equal(sim.Px(99.1m), sim.SingleFill(order).LastPx);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_restored_bracket_entry_activates_both_exits_without_canceling_them(bool hitStop)
    {
        using SimHarness original = SimHarness.Spot();
        original.Quote(1000, 100m, 100.1m)
            .At(1500, s => s.SubmitList(s.Orders.BracketOrder(original.Id, OrderSide.Buy, original.Qty(1m),
                original.Px(95m), original.Px(110m), entryPrice: original.Px(99m), entryType: OrderType.Limit)))
            .Quote(2000, 100m, 100.1m)
            .Run();
        var checkpoint = original.Exchange.CaptureDurableState();
        Assert.NotNull(checkpoint.PendingChildren);
        Assert.Equal(2, checkpoint.PendingChildren.Count);

        using SimHarness resumed = SimHarness.Spot();
        var orders = resumed.Exchange.RestoreDurableState(checkpoint);
        foreach (Order order in orders)
        {
            resumed.Engine.Cache.AddOrder(order);
        }

        int workingAfterEntry = 0;
        resumed.Quote(3000, 98.9m, 99m)
            .At(3500, _ => workingAfterEntry = resumed.Exchange.OpenOrderCount)
            .Quote(4000, hitStop ? 94m : 111m, hitStop ? 94.1m : 111.1m)
            .Run();

        Order entry = Assert.Single(orders, o => o.ParentOrderId is null);
        Order stop = Assert.Single(orders, o => o.Type == OrderType.StopMarket);
        Order target = Assert.Single(orders, o => o.IsSell && o.Type == OrderType.Limit);
        Assert.Empty(Assert.Single(checkpoint.Orders, row => row.NativeId == entry.VenueOrderId).Linked);
        Assert.Contains(stop.ClientOrderId, entry.LinkedOrderIds);
        Assert.Contains(target.ClientOrderId, entry.LinkedOrderIds);
        Assert.Equal(OrderStatus.Filled, entry.Status);
        Assert.Equal(2, workingAfterEntry);
        Assert.Equal(OrderStatus.Filled, hitStop ? stop.Status : target.Status);
        Assert.Equal(OrderStatus.Canceled, hitStop ? target.Status : stop.Status);
        Assert.True(Assert.Single(resumed.Positions).IsClosed);
        Assert.Equal(0, resumed.Exchange.OpenOrderCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RestoreOrder_cancels_only_the_explicit_sibling_of_an_OTO_entry(bool legacyLinks)
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? bracket = null;
        Order? sibling = null;
        IReadOnlyList<ClientOrderId>? savedLinks = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s =>
            {
                bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m),
                    sim.Px(95m), sim.Px(110m), entryPrice: sim.Px(99m), entryType: OrderType.Limit));
                sibling = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(90m)));
            })
            .Quote(2000, 100m, 100.1m)
            .At(2500, _ =>
            {
                sim.Exchange.Reset();
                Order entry = bracket!.First;
                // Older snapshots also passed the IDs of the two exits to RestoreOrder.
                ClientOrderId[] links = legacyLinks
                    ? [.. entry.LinkedOrderIds, sibling!.ClientOrderId]
                    : [sibling!.ClientOrderId];
                sim.Exchange.RestoreOrder(entry, entry.VenueOrderId!.Value, linkedOrderIds: links);
                sim.Exchange.RestoreOrder(sibling, sibling.VenueOrderId!.Value);
                foreach (Order exit in bracket.Orders.Skip(1))
                {
                    sim.Exchange.RestoreOrder(exit, exit.VenueOrderId!.Value);
                }

                savedLinks = sim.Exchange.CaptureDurableState().Orders.Single(o => o.NativeId == entry.VenueOrderId).Linked;
            })
            .Quote(3000, 98.9m, 99m)
            .Run();

        Assert.Equal(OrderStatus.Filled, bracket!.First.Status);
        Assert.Equal(OrderStatus.Canceled, sibling!.Status);
        Assert.Equal(sibling.ClientOrderId, Assert.Single(savedLinks!));
        Assert.All(bracket.Orders.Skip(1), exit => Assert.Equal(OrderStatus.Accepted, exit.Status));
        Assert.Equal(2, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void Restored_orders_do_not_reuse_prior_trade_or_venue_identifiers()
    {
        using SimHarness sim = SimHarness.Spot();
        Order? first = null;
        Order? second = null;
        sim.Quote(1000, 101m, 102m)
            .At(1200, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(5m), sim.Px(100m))))
            .Quote(2000, 99m, 100m, 2m)
            .At(2300, s =>
            {
                sim.Exchange.Reset();
                sim.Exchange.RestoreOrder(first!, first!.VenueOrderId!.Value);
                second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95m)));
            })
            .Quote(3000, 99m, 100m, 3m).Run();

        Assert.NotEqual(first!.VenueOrderId, second!.VenueOrderId);
        Assert.Equal(2, first.TradeIds.Distinct().Count());
        Assert.Equal(OrderStatus.Filled, first.Status);
    }

    [Fact]
    public void Restoring_a_partial_bid_locks_only_the_unfilled_notional_and_fees()
    {
        using SimHarness sim = SimHarness.Spot();
        Order? first = null;
        sim.Quote(1000, 101m, 102m)
            .At(1200, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(5m), sim.Px(100m))))
            .Quote(2000, 99m, 100m, 2m)
            .At(2300, _ =>
            {
                sim.Exchange.Reset();
                sim.Exchange.RestoreOrder(first!, first!.VenueOrderId!.Value);
                sim.Exchange.InitializeAccount();
            })
            .Quote(3000, 101m, 102m).Run();

        Assert.Equal(3m, first!.LeavesQuantity.Value);
        Assert.Equal(300.6m, sim.Account.BalanceLocked(Currencies.USDT)!.Value.Amount);
    }

    [Fact]
    public void Mass_status_retains_instructions_and_trailing_parameters()
    {
        using SimHarness sim = SimHarness.Spot();
        sim.Quote(1000, 100m, 101m)
            .At(1250, s =>
            {
                s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m)));
                s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(3m), sim.Px(98m),
                    TimeInForce.Gtd, Scripted.Ms(9000), postOnly: true, displayQuantity: sim.Qty(1m)));
                s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Sell, sim.Qty(1m),
                    100m, TrailingOffsetType.Ticks, reduceOnly: true));
            })
            .Quote(2000, 100m, 101m).Run();

        var rows = sim.Exchange.GenerateMassStatus().OrderReports;
        var limit = Assert.Single(rows, r => r.OrderType == OrderType.Limit);
        Assert.True(limit.PostOnly);
        Assert.Equal(sim.Qty(1m), limit.DisplayQuantity);
        Assert.Equal(Scripted.Ms(9000), limit.ExpireTime);
        var stop = Assert.Single(rows, r => r.OrderType == OrderType.TrailingStopMarket);
        Assert.True(stop.ReduceOnly);
        Assert.Equal(100m, stop.TrailingOffset);
        Assert.Equal(TrailingOffsetType.Ticks, stop.TrailingOffsetType);
    }
}
