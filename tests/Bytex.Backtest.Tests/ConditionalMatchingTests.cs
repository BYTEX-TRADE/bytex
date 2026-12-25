using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;

namespace Bytex.Backtest.Tests;

public sealed class ConditionalMatchingTests
{
    [Fact]
    public void Trailing_limit_offsets_in_ticks_move_with_the_trigger()
    {
        using SimHarness sim = SimHarness.Spot();
        TrailingStopLimitOrder? order = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => order = s.Submit(s.Orders.TrailingStopLimit(sim.Id, OrderSide.Sell, sim.Qty(1m), 100m, 20m, TrailingOffsetType.Ticks)))
            .Quote(2000, 102m, 102.1m).Run();
        Assert.Equal([sim.Px(98.8m), sim.Px(100.8m)], order!.Events.OfType<OrderUpdated>().Select(e => e.Price!.Value));
        Assert.Equal(sim.Px(101m), order.TriggerPrice);
    }

    [Fact]
    public void Triggered_trailing_limit_enters_the_resting_queue_only_after_the_trigger()
    {
        using SimHarness sim = SimHarness.Spot();
        TrailingStopLimitOrder? order = null;
        int? before = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => order = s.Submit(s.Orders.TrailingStopLimit(sim.Id, OrderSide.Sell, sim.Qty(1m), 1m, .2m)))
            .At(1600, _ => before = sim.Exchange.QueuePosition(order!))
            .Quote(2000, 97m, 97.1m).Run();
        Assert.Null(before);
        Assert.Equal(OrderStatus.Triggered, order!.Status);
        Assert.Equal(1, sim.Exchange.QueuePosition(order));
    }

    [Theory]
    [InlineData(OrderSide.Buy, 103, 103.2, 103.1)]
    [InlineData(OrderSide.Sell, 97, 96.8, 96.9)]
    public void An_explicit_trailing_trigger_derives_the_limit_before_matching(OrderSide side, decimal trigger, decimal limit, decimal execution)
    {
        using SimHarness sim = SimHarness.Spot();
        TrailingStopLimitOrder? order = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => order = s.Submit(s.Orders.TrailingStopLimit(sim.Id, side, sim.Qty(1m), 1m, .2m, triggerPrice: sim.Px(trigger))))
            .Quote(2000, execution, execution).Run();
        Assert.Equal(sim.Px(limit), order!.Price);
        Assert.Equal(sim.Px(execution), sim.SingleFill(order).LastPx);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Dormant_trail_cannot_activate_on_quantity_amendment(bool limit)
    {
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => order = limit
                ? s.Submit(s.Orders.TrailingStopLimit(sim.Id, OrderSide.Buy, sim.Qty(1m), 1m, .2m, activationPrice: sim.Px(95m)))
                : s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Buy, sim.Qty(1m), 1m, activationPrice: sim.Px(95m))))
            .At(1600, s => s.Modify(order!, quantity: sim.Qty(2m)))
            .Quote(2000, 100m, 100.1m).Run();
        Assert.Equal(OrderStatus.Accepted, order!.Status);
        Assert.Equal(2m, order.Quantity.Value);
        Assert.Empty(sim.Fills(order));
    }

    [Fact]
    public void First_price_initializes_a_trail_without_synthetic_zero_update()
    {
        using SimHarness sim = SimHarness.Spot();
        TrailingStopMarketOrder? order = null;
        sim.Funding(1000, 0m)
            .At(1500, s => order = s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Buy, sim.Qty(1m), 1m)))
            .Quote(2000, 100m, 100.1m).Run();
        Assert.Equal(OrderStatus.Accepted, order!.Status);
        Assert.Equal(sim.Px(101.1m), Assert.Single(order.Events.OfType<OrderUpdated>()).TriggerPrice);
    }

    [Fact]
    public void A_last_price_trail_ignores_quote_only_improvements()
    {
        using SimHarness sim = SimHarness.Spot();
        TrailingStopMarketOrder? order = null;
        sim.Quote(1000, 100m, 100.1m).Trade(1100, 100.05m)
            .At(1500, s => order = s.Submit(s.Orders.TrailingStopMarket(sim.Id, OrderSide.Sell, sim.Qty(1m), 1m, triggerType: TriggerType.LastPrice)))
            .Quote(2000, 103m, 103.1m).Run();
        Assert.Equal(sim.Px(99.05m), order!.TriggerPrice);
        Assert.Equal(OrderStatus.Accepted, order.Status);
    }

    [Theory]
    [InlineData(TriggerType.MarkPrice)]
    [InlineData(TriggerType.IndexPrice)]
    public void Reference_stops_trigger_only_on_their_own_stream_and_execute_at_the_current_bid(TriggerType type)
    {
        using SimHarness sim = SimHarness.Spot();
        StopMarketOrder? order = null;
        IData Reference(long time, decimal price) => type == TriggerType.MarkPrice
            ? new MarkPriceUpdate(sim.Id, sim.Px(price), Scripted.Ms(time), Scripted.Ms(time))
            : new IndexPriceUpdate(sim.Id, sim.Px(price), Scripted.Ms(time), Scripted.Ms(time));
        sim.Engine.AddData([Reference(1100, 100m), Reference(3000, 98.9m)]);
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => order = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(99m), type)))
            .Quote(2000, 98m, 98.1m).Quote(2500, 99.3m, 99.4m).Run();
        var fill = sim.SingleFill(order!);
        Assert.Equal(Scripted.Ms(3000), fill.EventTime);
        Assert.Equal(sim.Px(99.3m), fill.LastPx);
    }

    [Fact]
    public void An_ask_only_snapshot_cannot_trigger_or_reject_a_sell_stop()
    {
        using SimHarness sim = SimHarness.Spot();
        StopMarketOrder? order = null;
        var full = Scripted.BookLevels(sim.Instrument, 1000, 100m, 100.1m);
        sim.Engine.AddData([full.Deltas[1]]);
        sim.At(1500, s => order = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(99m))))
            .BookSnapshot(2000, 100m, 100.1m, 3m, 1)
            .BookSnapshot(3000, 98m, 98.1m, 3m, 1).Run();
        Assert.Equal(Scripted.Ms(3000), sim.SingleFill(order!).EventTime);
    }

    [Theory]
    [InlineData(105)]
    [InlineData(99)]
    public void A_dormant_post_only_stop_can_be_edited_and_never_takes_at_activation(decimal limit)
    {
        using SimHarness sim = SimHarness.Spot();
        StopLimitOrder? order = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => order = s.Submit(s.Orders.StopLimit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(limit), sim.Px(102m), postOnly: true)))
            .At(1600, s => s.Modify(order!, price: sim.Px(104m)))
            .Quote(2000, 101.9m, 102m).Run();
        Assert.Single(order!.Events.OfType<OrderUpdated>());
        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Empty(sim.Fills(order));
    }

    [Fact]
    public void Quantity_only_post_only_amendment_cannot_take_a_touch()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { FillModel = new FillModel(probFillOnLimit: 0m) });
        LimitOrder? order = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => order = s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(100m), postOnly: true)))
            .Quote(2000, 99.9m, 100m).At(2500, s => s.Modify(order!, quantity: sim.Qty(2m)))
            .Quote(3000, 99.9m, 100m).Run();
        Assert.Empty(sim.Fills(order!));
        Assert.Single(order!.Events.OfType<OrderModifyRejected>());
        Assert.Equal(1m, order.Quantity.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Crossing_amendment_on_a_triggered_limit_uses_the_opposite_quote_unless_post_only(bool postOnly)
    {
        using SimHarness sim = SimHarness.Spot();
        StopLimitOrder? order = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => order = s.Submit(s.Orders.StopLimit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(100m), sim.Px(102m), postOnly: postOnly)))
            .Quote(2000, 101.9m, 102m).At(2500, s => s.Modify(order!, price: sim.Px(102.3m)))
            .Quote(3000, 101.9m, 102m).Run();
        if (postOnly)
        {
            Assert.Empty(sim.Fills(order!));
            Assert.Single(order!.Events.OfType<OrderModifyRejected>());
        }
        else
        {
            Assert.Equal(sim.Px(102m), sim.SingleFill(order!).LastPx);
            Assert.Equal(LiquiditySide.Taker, sim.SingleFill(order!).LiquiditySide);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Restored_working_limits_keep_their_trigger_or_conversion(bool converted)
    {
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        sim.Quote(1000, 100m, 100.1m, .5m)
            .At(1500, s => order = converted
                ? s.Submit(s.Orders.MarketToLimit(sim.Id, OrderSide.Buy, sim.Qty(1m)))
                : s.Submit(s.Orders.StopLimit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(100m), sim.Px(102m))))
            .Quote(2000, 101.9m, 102m)
            .At(2500, _ =>
            {
                sim.Exchange.Reset();
                sim.Exchange.RestoreOrder(order!, order!.VenueOrderId!.Value);
            })
            .Quote(3000, 99.8m, 99.9m).Run();
        Assert.Equal(OrderStatus.Filled, order!.Status);
        Assert.Equal(1m, order.FilledQuantity.Value);
        Assert.Equal(converted ? 2 : 1, sim.Fills(order).Count);
        Assert.Equal(converted ? 0 : 1, order.Events.OfType<OrderTriggered>().Count());
    }

    [Theory]
    [InlineData(OrderType.StopMarket)]
    [InlineData(OrderType.MarketIfTouched)]
    [InlineData(OrderType.TrailingStopMarket)]
    public void Triggered_market_orders_cancel_the_remainder_after_a_thin_quote(OrderType type)
    {
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s =>
            {
                order = type switch
                {
                    OrderType.StopMarket => s.Orders.StopMarket(sim.Id, OrderSide.Sell, sim.Qty(2m), sim.Px(99m)),
                    OrderType.MarketIfTouched => s.Orders.MarketIfTouched(sim.Id, OrderSide.Buy, sim.Qty(2m), sim.Px(99m)),
                    _ => s.Orders.TrailingStopMarket(sim.Id, OrderSide.Sell, sim.Qty(2m), 1m),
                };
                s.Submit(order);
            })
            .Quote(2000, 98m, 98.1m, .5m).Quote(3000, 97m, 97.1m).Run();

        Assert.Equal(.5m, order!.FilledQuantity.Value);
        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void A_triggered_stop_participates_across_bars_until_the_remainder_is_filled()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarVolumeShare = .1m });
        StopMarketOrder? order = null;
        sim.Bar(1000, 100m, 100m, 100m, 100m, 10m)
            .At(1500, s => order = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Sell, sim.Qty(2m), sim.Px(99m))))
            .Bar(2000, 98m, 98m, 98m, 98m, 10m)
            .Bar(3000, 102m, 102m, 102m, 102m, 10m).Run();
        Assert.Equal(OrderStatus.Filled, order!.Status);
        Assert.Equal([Scripted.Ms(2000), Scripted.Ms(3000)], sim.Fills(order).Select(f => f.EventTime));
        Assert.Single(order.Events.OfType<OrderTriggered>());
    }

    [Theory]
    [InlineData("accepted")]
    [InlineData("updated")]
    [InlineData("triggered")]
    [InlineData("trailing")]
    public void Synchronous_cancellation_stops_the_matching_step(string stage)
    {
        using SimHarness sim = SimHarness.Spot();
        Order? order = null;
        sim.Engine.TradingRuntime.MessageBus.Subscribe("events.*", e =>
        {
            if (order is not null && e is OrderEvent update && update.ClientOrderId == order.ClientOrderId &&
                ((stage is "accepted" or "trailing" && e is OrderAccepted) ||
                 (stage == "updated" && e is OrderUpdated) || (stage == "triggered" && e is OrderTriggered)))
            {
                sim.Strategy.Cancel(order);
            }
        });
        sim.Quote(1000, 100m, 100.1m).At(1500, s =>
        {
            order = stage switch
            {
                "triggered" => s.Orders.StopMarket(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(101m)),
                "trailing" => s.Orders.TrailingStopMarket(sim.Id, OrderSide.Buy, sim.Qty(1m), 1m),
                _ => s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(stage == "accepted" ? 100.2m : 99m)),
            };
            s.Submit(order);
        }).At(1600, s =>
        {
            if (stage == "updated")
            {
                s.Modify(order!, price: sim.Px(100.2m));
            }
        }).Quote(2000, 101.1m, 101.2m).Run();
        Assert.Equal(OrderStatus.Canceled, order!.Status);
        Assert.IsType<OrderCanceled>(order.LastEvent);
        Assert.Empty(sim.Fills(order));
        Assert.Empty(sim.Positions);
    }

    [Theory]
    [InlineData(98, true)]
    [InlineData(100, false)]
    public void A_stop_crossing_with_no_available_capacity_is_active_at_the_next_open(int low, bool crossed)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BarVolumeShare = .1m });
        StopMarketOrder? order = null;
        sim.Bar(1000, 100m, 100m, 100m, 100m, 10m)
            .At(1500, s => order = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(99m))))
            .Bar(2000, 100m, 100m, low, 100m, 0m)
            .Bar(3000, 102m, 103m, 101m, 102m, 10m).Run();

        if (!crossed)
        {
            Assert.Empty(order!.Events.OfType<OrderTriggered>());
            Assert.Empty(sim.Fills(order));
            return;
        }
        Assert.Equal(Scripted.Ms(2000), Assert.Single(order!.Events.OfType<OrderTriggered>()).EventTime);
        var fill = Assert.Single(sim.Fills(order));
        Assert.Equal(Scripted.Ms(3000), fill.EventTime);
        Assert.Equal(102m, fill.LastPx.Value);
        Assert.Equal(1m, fill.LastQty.Value);
        Assert.Equal(OrderStatus.Filled, order.Status);
    }

    [Theory]
    [InlineData(TriggerType.MarkPrice)]
    [InlineData(TriggerType.IndexPrice)]
    public void Reference_orders_trigger_without_quotes_and_fill_once_a_quote_arrives(TriggerType type)
    {
        using SimHarness sim = SimHarness.Perp();
        StopMarketOrder? stop = null;
        MarketIfTouchedOrder? touched = null;
        IData Reference(long time, decimal price) => type == TriggerType.MarkPrice
            ? new MarkPriceUpdate(sim.Id, sim.Px(price), Scripted.Ms(time), Scripted.Ms(time))
            : new IndexPriceUpdate(sim.Id, sim.Px(price), Scripted.Ms(time), Scripted.Ms(time));
        sim.Engine.AddData([Reference(2000, 98m), Reference(2500, 105m), Reference(3000, 100m)]);
        sim.Funding(1000, 0m)
            .At(1500, s =>
            {
                stop = s.Submit(s.Orders.StopMarket(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(99m), type));
                touched = s.Submit(s.Orders.MarketIfTouched(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(105m), type));
            })
            .Quote(4000, 100m, 100.1m, size: 10m)
            .Run();

        Assert.Equal(Scripted.Ms(2000), Assert.Single(stop!.Events.OfType<OrderTriggered>()).EventTime);
        Assert.Equal(Scripted.Ms(2500), Assert.Single(touched!.Events.OfType<OrderTriggered>()).EventTime);
        Assert.Equal(Scripted.Ms(4000), sim.SingleFill(stop).EventTime);
        Assert.Equal(Scripted.Ms(4000), sim.SingleFill(touched).EventTime);
        Assert.Equal(sim.Px(100m), sim.SingleFill(stop).LastPx);
        Assert.Equal(sim.Px(100m), sim.SingleFill(touched).LastPx);
    }
}
