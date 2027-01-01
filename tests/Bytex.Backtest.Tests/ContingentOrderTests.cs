using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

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

    [Theory]
    [InlineData(ContingencyType.Oco, 1, true)]
    [InlineData(ContingencyType.Oco, 2, true)]
    [InlineData(ContingencyType.Ouo, 1, true)]
    [InlineData(ContingencyType.Ouo, 2, true)]
    [InlineData(ContingencyType.Oco, 1, false)]
    public void An_exit_cancelled_before_it_arrives_takes_no_hold_when_its_sibling_partly_fills(ContingencyType contingency, int cancelled, bool entryFirst)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            LatencyModel = LatencyModel.Uniform(TimeSpan.FromSeconds(1)),
            StartingBalances = [new Money(10_000m, Currencies.USDT), new Money(4m, Currencies.BTC)],
        });
        OrderList? list = null;
        decimal lockedWhileResting = -1m;
        decimal leftResting = -1m;
        sim.Quote(1000, 99m, 100m)
            .At(1500, s => list = s.SubmitList(EntryWithUnrestrictedExits(s, sim, contingency, entryFirst)))
            // The exit is still on its way, so the engine cancels it without asking the venue.
            .At(1700, s => s.Cancel(Exit(list!, cancelled)))
            .Quote(3000, 99m, 100m)
            .Quote(5000, cancelled == 1 ? 110m : 89m, cancelled == 1 ? 111m : 90m, size: 0.5m)
            .At(6000, s =>
            {
                Order other = Exit(list!, 3 - cancelled);
                lockedWhileResting = s.Store.AccountForVenue(sim.Id.Venue)!.Balances[Currencies.BTC].Locked.Amount;
                leftResting = other.IsClosed ? 0m : other.LeavesQuantity.Value;
                s.CancelAll(sim.Id);
            })
            .Quote(8000, 99m, 100m)
            .Run();

        Assert.Equal(0.5m, Exit(list!, 3 - cancelled).FilledQuantity.Value);
        // Only what is still resting is held: nothing for the exit the venue never worked.
        Assert.Equal(leftResting, lockedWhileResting);
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
        Assert.Equal(0m, sim.Account.Balances[Currencies.BTC].Locked.Amount);
    }

    // A bracket marks its exits reduce-only, which a cash venue takes no hold for. A list built by hand need not.
    private static OrderList EntryWithUnrestrictedExits(ScriptedStrategy strategy, SimHarness sim, ContingencyType contingency, bool entryFirst)
    {
        OrderListId listId = strategy.Orders.GenerateOrderListId();
        ClientOrderId entryId = strategy.Orders.GenerateClientOrderId();
        ClientOrderId stopId = strategy.Orders.GenerateClientOrderId();
        ClientOrderId targetId = strategy.Orders.GenerateClientOrderId();

        OrderParams Params(ClientOrderId id, OrderSide side, ContingencyType type, ClientOrderId[] linked, ClientOrderId? parent) => new()
        {
            ModuleHostId = strategy.ModuleHostId,
            StrategyId = strategy.StrategyId,
            MarketKey = sim.Id,
            ClientOrderId = id,
            Side = side,
            Quantity = sim.Qty(2m),
            Contingency = type,
            OrderListId = listId,
            LinkedOrderIds = linked,
            ParentOrderId = parent,
            InitId = Guid.NewGuid(),
            CreatedTime = strategy.Now,
        };

        Order entry = MarketOrder.Create(Params(entryId, OrderSide.Buy, ContingencyType.Oto, [stopId, targetId], null));
        Order stop = StopMarketOrder.Create(Params(stopId, OrderSide.Sell, contingency, [targetId], entryId), sim.Px(90m));
        Order target = LimitOrder.Create(Params(targetId, OrderSide.Sell, contingency, [stopId], entryId), sim.Px(110m));
        return new OrderList(listId, entryFirst ? [entry, stop, target] : [stop, entry, target]);
    }

    /// <summary>The stop is exit 1 and the target exit 2, wherever the entry sits in the list.</summary>
    private static Order Exit(OrderList list, int number) => list.Orders.Where(o => o.ParentOrderId is not null).ElementAt(number - 1);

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
}
