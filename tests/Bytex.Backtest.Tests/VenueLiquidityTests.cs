using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Orders;

namespace Bytex.Backtest.Tests;

public sealed class VenueLiquidityTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_depth_budget_is_shared_by_makers_and_takers(bool makerFirst)
    {
        using SimHarness sim = SimHarness.Spot();
        Order? maker = null;
        Order? taker = null;
        sim.Quote(1000, 100m, 101m)
            .At(1400, s => maker = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(makerFirst ? 100.01m : 99.5m))))
            .BookDepth(2000, 99.99m, 100m, 1m, 2)
            .At(2300, s =>
            {
                taker = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(2m)));
                if (!makerFirst)
                {
                    s.Modify(maker!, price: sim.Px(100m));
                }
            })
            .Quote(3000, 100m, 102m).Run();

        Assert.Equal(2m, maker!.FilledQuantity.Value + taker!.FilledQuantity.Value);
        Assert.Equal(makerFirst ? 1m : 2m, taker.FilledQuantity.Value);
        if (makerFirst)
        {
            Assert.Equal(100.01m, sim.SingleFill(taker).LastPx.Value);
        }
    }

    [Fact]
    public void A_trade_cannot_replenish_levels_a_taker_already_consumed()
    {
        using SimHarness sim = SimHarness.Spot();
        Order? second = null;
        sim.BookDepth(1000, 99.99m, 100m, 1m, 2)
            .At(1400, s => s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m))))
            .Trade(1500, 100m, 2m)
            .At(1600, s => second = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(2m))))
            .Quote(2000, 105m, 106m).Run();

        Assert.Equal(100.01m, sim.SingleFill(second!).LastPx.Value);
        Assert.Equal(OrderStatus.Canceled, second!.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_new_quote_overrides_inconsistent_depth(bool liveBook)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { LiveBook = liveBook });
        Order? buy = null;
        sim.BookDepth(1000, 99.99m, 100m, 1m, 2)
            .Quote(2000, 104m, 105m, 1m)
            .At(2500, s => buy = s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(2m))))
            .Quote(3000, 105m, 106m).Run();

        Assert.Equal(105m, sim.SingleFill(buy!).LastPx.Value);
        Assert.Equal(OrderStatus.Canceled, buy!.Status);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    [InlineData(true, 1)]
    public void Market_to_limit_uses_only_the_first_remaining_level(bool depleted, int slip)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { FillModel = new FillModel(probSlippage: slip) });
        Order? order = null;
        sim.BookDepth(1000, 99.99m, 100m, 2m, 3)
            .At(1200, s =>
            {
                if (depleted)
                {
                    s.Submit(s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(2m)));
                }

                order = s.Submit(s.Orders.MarketToLimit(sim.Id, OrderSide.Buy, sim.Qty(5m)));
            })
            .Quote(2000, 103m, 104m).Run();

        decimal price = 100m + (depleted ? .01m : 0m) + slip * .01m;
        Assert.Equal(sim.Px(price), order!.Price);
        Assert.Equal(price, sim.SingleFill(order).LastPx.Value);
        Assert.Equal(3m, order.LeavesQuantity.Value);
    }

    // The one-level rule belongs to the order's arrival. What rests afterwards is a limit order at that price, and a
    // later book that crosses it by two levels fills it from both.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_resting_market_to_limit_remainder_fills_from_every_level_that_crosses_it(bool buy)
    {
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        sim.BookSnapshot(1000, 99m, 101m, 2m, 1)
            .At(1500, s => order = s.Submit(s.Orders.MarketToLimit(sim.Id, buy ? OrderSide.Buy : OrderSide.Sell, sim.Qty(10m))))
            .BookSnapshot(2000, buy ? 98m : 101.5m, buy ? 100.5m : 103m, 3m, 2)
            .Run();

        Assert.Equal(sim.Px(buy ? 101m : 99m), order!.Price);
        Assert.Equal(8m, order.FilledQuantity.Value);
        Assert.All(sim.Fills(order), fill => Assert.Equal(order.Price, fill.LastPx));
    }

    [Fact]
    public void A_market_to_limit_remainder_amended_across_the_book_takes_every_level_it_reaches()
    {
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        sim.BookSnapshot(1000, 99m, 101m, 2m, 1)
            .At(1500, s => order = s.Submit(s.Orders.MarketToLimit(sim.Id, OrderSide.Buy, sim.Qty(10m))))
            .BookSnapshot(2000, 99m, 102m, 3m, 2)
            .At(2500, s => s.Modify(order!, price: sim.Px(103m)))
            .BookSnapshot(3000, 99m, 110m, 1m, 1)
            .Run();

        Assert.Equal(8m, order!.FilledQuantity.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_print_on_the_other_queue_never_grants_a_passive_touch(bool bid)
    {
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        decimal price = bid ? 100m : 101m;
        sim.BookDepth(1000, 100m, 101m, 5m, 2)
            .At(1250, s => order = s.Submit(s.Orders.Limit(sim.Id, bid ? OrderSide.Buy : OrderSide.Sell, sim.Qty(1m), sim.Px(price))))
            .Trade(2000, price, 7m, bid ? AggressorSide.Buyer : AggressorSide.Seller).Run();

        Assert.Empty(sim.Fills(order!));
        Assert.Equal(5m, sim.Exchange.SizeAhead(order!));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_through_print_matches_even_if_the_opposite_quote_is_missing(bool bid)
    {
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        var levels = Scripted.BookLevels(sim.Instrument, 1000, 100m, 101m);
        sim.Engine.AddData([levels.Deltas[bid ? 0 : 1]]);
        decimal price = bid ? 99.5m : 101.5m;
        sim.At(1300, s => order = s.Submit(s.Orders.Limit(sim.Id, bid ? OrderSide.Buy : OrderSide.Sell, sim.Qty(1m), sim.Px(price))))
            .Trade(2000, bid ? 99.3m : 101.7m, 2m, bid ? AggressorSide.Seller : AggressorSide.Buyer).Run();

        Assert.Equal(price, sim.SingleFill(order!).LastPx.Value);
    }

    [Fact]
    public void One_print_on_trade_only_data_rolls_the_touch_probability_once()
    {
        const int seed = 0;
        var rolls = new FillModel(probFillOnLimit: .5m, seed: seed);
        using SimHarness sim = SimHarness.Spot(new SimOptions { FillModel = rolls });
        Order? order = null;
        sim.Trade(1000, 100m, 1m)
            .At(1400, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(99m))))
            .Trade(2000, 99m, 1m, AggressorSide.Seller).Run();

        var reference = new FillModel(probFillOnLimit: .5m, seed: seed);
        Assert.Equal(reference.IsLimitFilled(), order!.Status == OrderStatus.Filled);
        for (int i = 0; i < 12; i++)
        {
            Assert.Equal(reference.IsLimitFilled(), rolls.IsLimitFilled());
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_continuously_crossing_limit_keeps_the_available_price_for_partial_fills(bool candle)
    {
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        if (candle)
        {
            sim.Bar(1000, 100m, 100m, 100m, 100m, 10m)
                .At(1400, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(3m), sim.Px(110m))))
                .Bar(2000, 100m, 101m, 99m, 100m, 10m)
                .Bar(3000, 100.5m, 101m, 99m, 100m, 10m);
        }
        else
        {
            sim.Quote(1000, 100m, 100.1m, 1m)
                .At(1400, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(3m), sim.Px(90m))))
                .Quote(2000, 101m, 101.1m, 1m)
                .Quote(3000, 99m, 99.1m, 1m);
        }

        sim.Run();
        decimal[] prices = candle ? [100m, 100m, 100.5m] : [100m, 101m, 99m];
        Assert.Equal(prices, sim.Fills(order!).Select(f => f.LastPx.Value));
        Assert.All(sim.Fills(order!), f => Assert.Equal(LiquiditySide.Taker, f.LiquiditySide));
    }

    [Theory]
    [InlineData(2, false)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public void Only_increased_size_loses_time_priority(int finalSize, bool decrease)
    {
        using SimHarness sim = SimHarness.Spot();
        Order? first = null;
        Order? second = null;
        int? rank = null;
        sim.Quote(1000, 99m, 101m)
            .At(1100, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(decrease ? 2m : 1m), sim.Px(100m))))
            .At(1200, s => second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(100m))))
            .At(1300, s =>
            {
                if (finalSize != first!.Quantity.Value)
                {
                    s.Modify(first!, quantity: sim.Qty(finalSize));
                }

                rank = sim.Exchange.QueuePosition(first);
            })
            .Trade(2000, 100m, 1m, AggressorSide.Seller).Run();

        bool moved = finalSize == 2;
        Assert.Equal(moved ? 2 : 1, rank);
        Assert.Equal(OrderStatus.Filled, (moved ? second : first)!.Status);
        Assert.Empty(sim.Fills((moved ? first : second)!));
    }

    [Fact]
    public void A_refreshed_iceberg_slice_rejoins_behind_an_existing_order()
    {
        using SimHarness sim = SimHarness.Spot();
        Order? first = null;
        Order? second = null;
        int? rank = null;
        sim.Quote(1000, 99m, 101m)
            .At(1100, s => first = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(3m), sim.Px(100m), displayQuantity: sim.Qty(1m))))
            .At(1200, s => second = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(100m))))
            .Trade(1500, 100m, 1m, AggressorSide.Seller)
            .At(1600, _ => rank = sim.Exchange.QueuePosition(first!))
            .Trade(2000, 100m, 1m, AggressorSide.Seller).Run();

        Assert.Equal(2, rank);
        Assert.Equal(OrderStatus.Filled, second!.Status);
        Assert.Equal(1m, first!.FilledQuantity.Value);
    }
}
