using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Orders;

namespace Bytex.Backtest.Tests;

// A held stop starts working where its parent filled. When that is already past the trigger, the trigger is a price
// the market did not offer the stop: filling there books money from nothing.
public sealed class ReleasedStopPriceTests
{
    [Theory]
    [InlineData(OrderSide.Buy, 110, 85, 90, 95, OrderType.StopMarket)]
    [InlineData(OrderSide.Sell, 70, 95, 90, 85, OrderType.StopMarket)]
    [InlineData(OrderSide.Buy, 110, 85, 90, 95, OrderType.StopLimit)]
    [InlineData(OrderSide.Sell, 70, 95, 90, 85, OrderType.StopLimit)]
    public void A_stop_released_past_its_trigger_does_not_fill_at_the_trigger(OrderSide side, int before, int after, int entry, int stop, OrderType stopType)
    {
        using SimHarness sim = SimHarness.Perp();
        OrderList? bracket = null;
        sim.Bar(1000, before, before + 1, before - 1, before)
            .At(1000, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, side, sim.Qty(1m), sim.Px(stop),
                sim.Px(side == OrderSide.Buy ? 120m : 60m), entryPrice: sim.Px(entry), entryType: OrderType.Limit, stopLossType: stopType)))
            .Bar(2000, before, Math.Max(before, after) + 1, Math.Min(before, after) - 1, after)
            .Run();

        Assert.Equal(sim.Px(entry), sim.SingleFill(bracket!.First).LastPx);
        Order protective = bracket.Orders[1];
        decimal direction = side == OrderSide.Buy ? 1m : -1m;
        // Buying at 90 and selling at 95 in the same move would be a profit nothing traded.
        Assert.All(sim.Fills(protective), fill => Assert.True((fill.LastPx.Value - entry) * direction <= 0m, $"filled at {fill.LastPx}"));
        if (stopType == OrderType.StopMarket)
        {
            Assert.Equal(sim.Px(entry), sim.SingleFill(protective).LastPx);
        }
        else
        {
            // Its limit is beyond the market, so it rests there.
            Assert.Equal(OrderStatus.Triggered, protective.Status);
        }
    }

    // A bracket sent from a fill callback halfway down a bar enters where the path has got to, which the strategy's
    // stop, worked out from the last close, may already be above.
    [Fact]
    public void A_bracket_sent_from_a_mid_bar_fill_does_not_sell_its_stop_above_the_market()
    {
        using SimHarness sim = SimHarness.Perp();
        OrderList? bracket = null;
        sim.Bar(1000, 110m, 111m, 109m, 110m)
            .At(1000, s =>
            {
                s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(90m)));
                bool sent = false;
                s.Filled = _ =>
                {
                    if (!sent)
                    {
                        sent = true;
                        bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95m), sim.Px(120m)));
                    }
                };
            })
            .Bar(2000, 110m, 111m, 84m, 85m)
            .Run();

        decimal entry = sim.SingleFill(bracket!.First).LastPx.Value;
        Assert.True(entry < 95m);
        Assert.Equal(sim.Px(entry), sim.SingleFill(bracket.Orders[1]).LastPx);
    }

    // The price a parent filled at belongs to its own held stop and to no other order amended while that stop fills.
    [Fact]
    public void A_parent_price_is_not_applied_to_another_order_amended_during_the_release()
    {
        using SimHarness sim = SimHarness.Perp();
        OrderList? bracket = null;
        Order? other = null;
        sim.Bar(1000, 110m, 111m, 109m, 110m)
            .At(1000, s =>
            {
                other = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(150m)));
                bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95m), sim.Px(120m),
                    entryPrice: sim.Px(90m), entryType: OrderType.Limit));
                s.Filled = fill =>
                {
                    if (fill.ClientOrderId == bracket.Orders[1].ClientOrderId)
                    {
                        s.Modify(other, triggerPrice: sim.Px(84m));
                    }
                };
            })
            .Bar(2000, 110m, 111m, 84m, 85m)
            .Run();

        Assert.Equal(sim.Px(84m), sim.SingleFill(other!).LastPx);
    }
}
