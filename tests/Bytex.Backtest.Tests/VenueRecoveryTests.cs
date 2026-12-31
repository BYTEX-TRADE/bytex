using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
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
    public void A_restored_resting_order_stands_behind_the_first_book_the_venue_sees()
    {
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        sim.Quote(1000, 101m, 102m)
            .At(1200, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(100m))))
            .At(1500, _ =>
            {
                sim.Exchange.Reset();
                sim.Exchange.RestoreOrder(order!, order!.VenueOrderId!.Value);
            })
            .BookDepth(2000, bid: 100m, ask: 101m, size: 50m, levels: 3)
            .Trade(3000, 100m, size: 1m, aggressor: AggressorSide.Seller)
            .Run();

        Assert.Empty(sim.Fills(order!));
        Assert.Equal(49m, sim.Exchange.SizeAhead(order!));
    }

    /// <summary>Submits a resting bid at 100, then puts it back into a venue that has seen nothing.</summary>
    private static SimHarness RestartedWithABid(Action<Order> resting, bool liveBook = false)
    {
        SimHarness sim = SimHarness.Spot(new SimOptions { LiveBook = liveBook });
        Order? order = null;
        sim.Quote(1000, 101m, 102m)
            .At(1200, s => resting(order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(2m), sim.Px(100m)))))
            .At(1500, _ =>
            {
                sim.Exchange.Reset();
                sim.Exchange.RestoreOrder(order!, order!.VenueOrderId!.Value);
            });
        return sim;
    }

    [Fact]
    public void A_restored_order_keeps_waiting_until_the_depth_reaches_its_price()
    {
        Order? order = null;
        using SimHarness sim = RestartedWithABid(o => order = o);
        sim.BookDepth(2000, bid: 101m, ask: 102m, size: 5m, levels: 3)
            .BookDepth(2500, bid: 100m, ask: 101m, size: 50m, levels: 3)
            .Trade(3000, 100m, size: 1m, aggressor: AggressorSide.Seller)
            .Run();

        Assert.Empty(sim.Fills(order!));
        Assert.Equal(49m, sim.Exchange.SizeAhead(order!));
    }

    [Fact]
    public void A_restored_order_stands_behind_a_quote_that_reaches_it()
    {
        Order? order = null;
        using SimHarness sim = RestartedWithABid(o => order = o, liveBook: true);
        sim.Quote(2000, 100m, 101m, 50m)
            .Trade(3000, 100m, size: 1m, aggressor: AggressorSide.Seller)
            .Run();

        Assert.Empty(sim.Fills(order!));
        Assert.Equal(49m, sim.Exchange.SizeAhead(order!));
    }

    [Fact]
    public void A_part_filled_restored_order_stays_at_the_front()
    {
        Order? order = null;
        using SimHarness sim = RestartedWithABid(o => order = o);
        sim.Trade(1800, 100m, size: 1m, aggressor: AggressorSide.Seller)
            .BookDepth(2000, bid: 100m, ask: 101m, size: 50m, levels: 3)
            .Run();

        Assert.Equal(1m, order!.FilledQuantity.Value);
        Assert.Equal(0m, sim.Exchange.SizeAhead(order));
    }

    [Fact]
    public void A_restored_order_keeps_its_place_before_an_order_submitted_after_the_restart()
    {
        Order? restored = null;
        Order? later = null;
        using SimHarness sim = RestartedWithABid(o => restored = o);
        sim.At(1700, s => later = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(100m))))
            .BookDepth(2000, bid: 100m, ask: 101m, size: 50m, levels: 3)
            .Run();

        Assert.Equal(1, sim.Exchange.QueuePosition(restored!));
        Assert.Equal(2, sim.Exchange.QueuePosition(later!));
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
