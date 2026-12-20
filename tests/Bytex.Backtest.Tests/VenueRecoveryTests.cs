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
    public void A_restored_trailing_stop_still_waits_for_its_activation_price()
    {
        // Sell trailing stop, offset 1.00, activates at 105.00. It is still dormant when the venue restarts, so it has
        // no trigger yet. Restored, it must keep waiting, then trail from 106 and fire through 105.00.
        using SimHarness sim = SimHarness.Spot();
        TrailingStopMarketOrder? order = null;
        Exception? restore = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => order = s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Sell, sim.Qty(1m), 1.00m,
                activationPrice: sim.Px(105.00m))))
            .Quote(2000, 103.00m, 103.10m)
            .At(2300, _ =>
            {
                sim.Exchange.Reset();
                restore = Record.Exception(() => sim.Exchange.RestoreOrder(order!, order!.VenueOrderId!.Value));
                sim.Exchange.InitializeAccount();
            })
            .Quote(2500, 104.00m, 104.10m) // still short of 105.00: no trail, no trigger
            .Quote(3000, 106.00m, 106.10m) // activated, stop at 105.00
            .Quote(3500, 104.90m, 105.00m) // through the stop
            .Run();

        Assert.Null(restore);
        OrderFilled fill = sim.SingleFill(order!);
        Assert.Equal(Scripted.Ms(3500), fill.EventTime);
        Assert.Equal(sim.Px(104.90m), fill.LastPx);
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
