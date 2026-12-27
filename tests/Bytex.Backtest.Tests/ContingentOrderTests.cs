using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;

namespace Bytex.Backtest.Tests;

// Why: the simulated venue claims native support for contingent lists. A bracket must keep its exits dormant until
// the entry fills, and the first exit to fill must take the other one out of the book.
public sealed class ContingentOrderTests
{
    [Fact]
    public void A_reused_entry_id_cannot_activate_a_previous_runs_bracket()
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? first = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s =>
            {
                if (first is null)
                {
                    first = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m),
                        sim.Px(95m), sim.Px(110m), entryPrice: sim.Px(99m), entryType: OrderType.Limit));
                }
                else
                {
                    var second = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m),
                        sim.Px(94m), sim.Px(112m)));
                    Assert.Equal(first.First.ClientOrderId, second.First.ClientOrderId);
                }
            }).Quote(2000, 100m, 100.1m).Run();
        sim.Engine.Reset();
        sim.Quote(2500, 110.5m, 110.6m).Run();
        Assert.False(sim.Strategy.IsFaulted);
        Assert.Equal(2, sim.Exchange.OpenOrderCount);
        Assert.Equal(1m, Assert.Single(sim.Positions).Quantity.Value);
    }

    [Fact]
    public void A_move_during_insertion_can_fill_the_entry_and_its_protective_stop_together()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { LatencyModel = LatencyModel.Uniform(TimeSpan.FromMilliseconds(500)) });
        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1200, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m),
                sim.Px(95m), sim.Px(110m), entryPrice: sim.Px(99m), entryType: OrderType.Limit)))
            .Quote(1400, 94m, 94.1m)
            .Quote(2000, 94m, 94.1m)
            .Run();
        Assert.Equal(OrderStatus.Filled, bracket!.First.Status);
        Assert.Equal(sim.Px(94m), sim.SingleFill(bracket.Orders[1]).LastPx);
        Assert.Equal(OrderStatus.Canceled, bracket.Orders[2].Status);
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
        Assert.True(Assert.Single(sim.Positions).IsClosed);
    }

    [Fact]
    public void Canceling_a_partial_entry_activates_exits_only_for_the_filled_quantity()
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(5m),
                sim.Px(95m), sim.Px(110m), entryPrice: sim.Px(99m), entryType: OrderType.Limit)))
            .Quote(2000, 98.9m, 99m, size: 2m)
            .At(2200, s => s.Cancel(bracket!.First))
            .Quote(2500, 94m, 94.1m)
            .Run();
        Assert.Equal(OrderStatus.Canceled, bracket!.First.Status);
        Assert.Equal(sim.Qty(2m), sim.SingleFill(bracket.Orders[1]).LastQty);
        Assert.Equal(OrderStatus.Filled, bracket.Orders[1].Status);
        Assert.Equal(OrderStatus.Canceled, bracket.Orders[2].Status);
        Assert.True(Assert.Single(sim.Positions).IsClosed);
    }

    [Fact]
    public void A_partly_filled_linked_leg_remains_cancelable_when_the_sibling_finishes()
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? pair = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => pair = s.SubmitList(Contingent.SellExitPair(s, sim.Id, sim.Qty(2m), sim.Px(101m), sim.Px(99m))))
            .Quote(2000, 101.1m, 101.2m, size: 1m)
            .Quote(3000, 98.9m, 99m, size: 2m)
            .Run();
        Assert.Equal(sim.Qty(1m), pair!.Orders[0].FilledQuantity);
        Assert.Equal(OrderStatus.Canceled, pair.Orders[0].Status);
        Assert.Equal(OrderStatus.Filled, pair.Orders[1].Status);
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_held_stop_is_already_accepted_when_the_price_crosses_both_levels(bool gap)
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m),
                sim.Px(95m), sim.Px(110m), entryPrice: sim.Px(99m), entryType: OrderType.Limit)));
        if (gap)
        {
            sim.Quote(2000, 94m, 94.1m);
        }
        else
        {
            sim.Bar(2000, 100m, 100.5m, 94m, 96m);
        }

        sim.Run();
        Assert.Equal(OrderStatus.Filled, bracket!.First.Status);
        Assert.Equal(sim.Px(gap ? 94m : 95m), sim.SingleFill(bracket.Orders[1]).LastPx);
        Assert.Single(bracket.Orders[1].Events.OfType<OrderAccepted>());
        Assert.Equal(OrderStatus.Canceled, bracket.Orders[2].Status);
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
        Assert.True(Assert.Single(sim.Positions).IsClosed);
    }

    [Fact]
    public void A_partial_entry_stays_working_without_activating_the_exits()
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(5m),
                sim.Px(95m), sim.Px(110m), entryPrice: sim.Px(99m), entryType: OrderType.Limit)))
            .Quote(2000, 98.9m, 99m, size: 2m)
            .Run();
        Assert.Equal(OrderStatus.PartiallyFilled, bracket!.First.Status);
        Assert.Equal(1, sim.Exchange.OpenOrderCount);
        Assert.Equal(sim.Qty(3m), bracket.First.LeavesQuantity);
    }

    [Fact]
    public void Bracket_with_a_market_entry_fills_the_entry_and_puts_both_exits_to_work()
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? bracket = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95.00m), sim.Px(110.00m))))
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        Order entry = bracket!.Orders[0];
        Order stopLoss = bracket.Orders[1];
        Order takeProfit = bracket.Orders[2];
        Assert.Equal(sim.Px(100.10m), sim.SingleFill(entry).LastPx);
        Assert.Equal(OrderStatus.Accepted, stopLoss.Status);
        Assert.Equal(OrderStatus.Accepted, takeProfit.Status);
        Assert.Equal(2, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void Take_profit_fill_cancels_the_stop_loss_of_the_same_bracket()
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? bracket = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95.00m), sim.Px(110.00m))))
            .Quote(2000, 110.50m, 110.60m)
            .Quote(3000, 94.00m, 94.10m) // would have fired the stop had it still been working
            .Run();

        Order stopLoss = bracket!.Orders[1];
        Order takeProfit = bracket.Orders[2];
        OrderFilled fill = sim.SingleFill(takeProfit);
        Assert.Equal(sim.Px(110.00m), fill.LastPx);
        Assert.Equal(LiquiditySide.Maker, fill.LiquiditySide);
        Assert.Equal(OrderStatus.Canceled, stopLoss.Status);
        Assert.Equal(Scripted.Ms(2000), stopLoss.TsClosed);
        Assert.Equal(0m, sim.Engine.TradingRuntime.Portfolio.NetPosition(sim.Id));
    }

    [Fact]
    public void Stop_loss_fill_cancels_the_take_profit_of_the_same_bracket()
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? bracket = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95.00m), sim.Px(110.00m))))
            .Quote(2000, 94.80m, 94.90m)
            .Quote(3000, 111.00m, 111.10m)
            .Run();

        Order stopLoss = bracket!.Orders[1];
        Order takeProfit = bracket.Orders[2];
        Assert.Equal(sim.Px(94.80m), sim.SingleFill(stopLoss).LastPx);
        Assert.Equal(OrderStatus.Canceled, takeProfit.Status);
        Assert.Empty(sim.Fills(takeProfit));
    }

    [Fact]
    public void Exits_of_a_bracket_with_a_resting_limit_entry_stay_dormant_until_the_entry_fills()
    {
        // Entry: buy limit 99.00. Stop-loss 95.00, take-profit 101.00. Before the entry fills the market visits 101.50;
        // a live take-profit (sell limit 101.00) would have sold there.
        using SimHarness sim = SimHarness.Spot();
        OrderList? bracket = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95.00m), sim.Px(101.00m), entryPrice: sim.Px(99.00m), entryType: OrderType.Limit)))
            .Quote(2000, 101.50m, 101.60m)
            .At(2500, s => s.Note($"fills {bracket!.Orders.Sum(o => o.Events.OfType<OrderFilled>().Count())}"))
            .Quote(3000, 98.80m, 98.90m) // entry fills at 99.00
            .Quote(4000, 101.20m, 101.30m) // take-profit is now live and fills at 101.00
            .Run();

        Assert.Contains("2500|fills 0", sim.Strategy.Journal);
        Assert.Equal(sim.Px(99.00m), sim.SingleFill(bracket!.Orders[0]).LastPx);
        OrderFilled exit = sim.SingleFill(bracket.Orders[2]);
        Assert.Equal(sim.Px(101.00m), exit.LastPx);
        Assert.Equal(Scripted.Ms(4000), exit.EventTime);
        Assert.Equal(OrderStatus.Canceled, bracket.Orders[1].Status);
    }

    [Fact]
    public void Cancelling_the_unfilled_entry_cancels_its_dormant_exits()
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? bracket = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95.00m), sim.Px(101.00m), entryPrice: sim.Px(99.00m), entryType: OrderType.Limit)))
            .At(1600, s => s.Cancel(bracket!.Orders[0]))
            .Quote(2000, 94.00m, 94.10m)
            .Run();

        Assert.All(bracket!.Orders, o => Assert.Equal(OrderStatus.Canceled, o.Status));
        Assert.All(bracket.Orders, o => Assert.Empty(sim.Fills(o)));
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void Dormant_exit_is_announced_to_the_strategy_as_accepted_exactly_once()
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? bracket = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95.00m), sim.Px(101.00m), entryPrice: sim.Px(99.00m), entryType: OrderType.Limit)))
            .Quote(3000, 98.80m, 98.90m)
            .Run();

        Order stopLoss = bracket!.Orders[1];
        List<OrderAccepted> accepted = sim.Events.OfType<OrderAccepted>().Where(e => e.ClientOrderId == stopLoss.ClientOrderId).ToList();
        Assert.Single(accepted);
    }

    [Fact]
    public void One_cancels_other_pair_cancels_the_survivor_when_either_order_fills()
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? pair = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => pair = s.SubmitList(Contingent.SellExitPair(s, sim.Id, sim.Qty(1m), sim.Px(101.00m), sim.Px(99.00m))))
            .Quote(2000, 98.90m, 99.00m) // the stop fires at the 98.90 bid
            .Quote(3000, 101.50m, 101.60m)
            .Run();

        Assert.Equal(OrderStatus.Canceled, pair!.Orders[0].Status);
        Assert.Equal(sim.Px(98.90m), sim.SingleFill(pair.Orders[1]).LastPx);
    }

    [Fact]
    public void Venue_without_contingent_order_support_leaves_the_linked_order_working()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { SupportContingentOrders = false });
        OrderList? pair = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => pair = s.SubmitList(Contingent.SellExitPair(s, sim.Id, sim.Qty(1m), sim.Px(101.00m), sim.Px(99.00m))))
            .Quote(2000, 98.90m, 99.00m)
            .Quote(3000, 101.50m, 101.60m)
            .Run();

        Assert.Equal(OrderStatus.Filled, pair!.Orders[1].Status);
        Assert.Equal(sim.Px(101.00m), sim.SingleFill(pair.Orders[0]).LastPx); // nobody cancelled it, so it traded too
    }

    [Fact]
    public void A_dormant_exit_keeps_the_venue_order_id_it_was_given_when_it_starts_working()
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? bracket = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95.00m), sim.Px(101.00m), entryPrice: sim.Px(99.00m), entryType: OrderType.Limit)))
            .Quote(3000, 98.80m, 98.90m) // the entry fills, so the exits start working
            .Quote(4000, 98.80m, 98.90m)
            .Run();

        Order stopLoss = bracket!.Orders[1];
        Order takeProfit = bracket.Orders[2];

        // One acceptance each, and - the part that mattered - the venue holds the same venue order id its owner was
        // given. Working the exit as a fresh order gave it a second id at the venue that its owner never heard of, so a
        // cancel or a status report by venue id would have been about an order neither side could name.
        Assert.Single(sim.Events.OfType<OrderAccepted>(), e => e.ClientOrderId == stopLoss.ClientOrderId);
        Assert.Single(sim.Events.OfType<OrderAccepted>(), e => e.ClientOrderId == takeProfit.ClientOrderId);
        Assert.Equal(OrderStatus.Accepted, stopLoss.Status);
        Assert.Equal(2, sim.Exchange.OpenOrderCount);

        var atVenue = sim.Exchange.GenerateMassStatus().OrderReports;
        Assert.Equal(stopLoss.VenueOrderId, Assert.Single(atVenue, r => r.ClientOrderId == stopLoss.ClientOrderId).VenueOrderId);
        Assert.Equal(takeProfit.VenueOrderId, Assert.Single(atVenue, r => r.ClientOrderId == takeProfit.ClientOrderId).VenueOrderId);
    }

    [Theory]
    [InlineData(ContingencyType.Oco)]
    [InlineData(ContingencyType.Ouo)]
    public void Rejecting_the_second_leg_of_a_contingent_pair_cancels_the_accepted_first_leg(ContingencyType contingency)
    {
        // Market bid is 100.00. Limit sell at 105.00 rests, while the sell stop at 102.00 is already through the market
        // and rejected on admission. The venue must cancel the accepted limit leg rather than leave it orphaned.
        using SimHarness sim = SimHarness.Spot();
        OrderList? pair = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => pair = s.SubmitList(Contingent.SellExitPair(s, sim.Id, sim.Qty(1m), sim.Px(105.00m), sim.Px(102.00m), contingency)))
            .Quote(2000, 106.00m, 106.10m) // would fill an orphaned limit leg
            .Run();

        Assert.Equal(OrderStatus.Canceled, pair!.Orders[0].Status);
        Assert.Equal(OrderStatus.Rejected, pair.Orders[1].Status);
        Assert.Empty(sim.Fills(pair.Orders[0]));
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Theory]
    [InlineData(ContingencyType.Oco)]
    [InlineData(ContingencyType.Ouo)]
    public void Rejecting_the_first_leg_of_a_contingent_pair_cancels_the_second_leg_before_admission(ContingencyType contingency)
    {
        // First leg is a sell stop at 102.00 (rejected immediately against 100.00 bid). The linked limit sell at 99.00
        // would cross and fill immediately if SubmitList admitted it despite the first leg's rejection.
        using SimHarness sim = SimHarness.Spot();
        OrderList? pair = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s =>
            {
                OrderList raw = Contingent.SellExitPair(s, sim.Id, sim.Qty(1m), sim.Px(99.00m), sim.Px(102.00m), contingency);
                pair = s.SubmitList(new OrderList(raw.Id, [raw.Orders[1], raw.Orders[0]]));
            })
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        Assert.Equal(OrderStatus.Rejected, pair!.Orders[0].Status);
        Assert.Equal(OrderStatus.Canceled, pair.Orders[1].Status);
        Assert.Empty(sim.Fills(pair.Orders[1]));
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void Rejecting_one_leg_leaves_the_sibling_working_when_venue_does_not_support_contingent_orders()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { SupportContingentOrders = false });
        OrderList? pair = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s => pair = s.SubmitList(Contingent.SellExitPair(s, sim.Id, sim.Qty(1m), sim.Px(105.00m), sim.Px(102.00m), ContingencyType.Oco)))
            .Quote(2000, 106.00m, 106.10m)
            .Run();

        Assert.Equal(OrderStatus.Rejected, pair!.Orders[1].Status);
        Assert.Equal(OrderStatus.Filled, pair.Orders[0].Status);
    }

    [Fact]
    public void Rejecting_an_oto_entry_still_rejects_every_linked_bracket_child()
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? bracket = null;
        sim.Quote(1000, 100.00m, 100.10m)
            .At(1500, s =>
            {
                // Post-only buy limit at 101.00 crosses the 100.10 ask and is rejected by the matching engine.
                // Both linked OCO exits must still receive OrderRejected ("entry order rejected"), not OrderCanceled.
                OrderList list = s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95.00m), sim.Px(110.00m),
                    entryPrice: sim.Px(101.00m), entryType: OrderType.Limit, entryPostOnly: true);
                bracket = s.SubmitList(list);
            })
            .Quote(2000, 100.00m, 100.10m)
            .Run();

        Assert.All(bracket!.Orders, o => Assert.Equal(OrderStatus.Rejected, o.Status));
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }
}
