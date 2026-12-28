using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class VenueListTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_entry_closed_on_arrival_never_accepts_or_reserves_orphan_exits(bool postOnly)
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1400, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m),
                sim.Px(95m), sim.Px(110m), entryPrice: sim.Px(postOnly ? 101m : 99m), entryType: OrderType.Limit,
                timeInForce: postOnly ? TimeInForce.Gtc : TimeInForce.Ioc, entryPostOnly: postOnly)))
            .Quote(2000, 95m, 95.1m).Run();

        Assert.Equal(postOnly ? OrderStatus.Rejected : OrderStatus.Canceled, bracket!.First.Status);
        Assert.All(bracket.Orders.Skip(1), exit =>
        {
            Assert.Equal(bracket.First.Status, exit.Status);
            Assert.Empty(exit.Events.OfType<OrderAccepted>());
        });
        Assert.Empty(sim.Exchange.GenerateMassStatus().OrderReports);
        Assert.Equal(0m, sim.Account.BalanceLocked(Currencies.USDT)!.Value.Amount);
    }

    [Fact]
    public void Each_independent_leg_executes_against_its_own_market()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { BypassRisk = true });
        var other = TestInstruments.EthSpot(sim.Id.Venue);
        sim.Engine.AddInstrument(other);
        sim.Engine.AddData([Scripted.Quote(other, 1100, 19m, 20m)]);
        OrderList? list = null;
        sim.Quote(1000, 100m, 101m)
            .At(1300, s => list = s.SubmitList(s.Orders.CreateList([
                s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m)),
                s.Orders.Market(other.Id, OrderSide.Buy, other.MakeQuantity(1m))])))
            .Quote(2000, 100m, 101m).Run();

        Assert.Equal(101m, sim.SingleFill(list!.First).LastPx.Value);
        Assert.Equal(20m, sim.SingleFill(list.Orders[1]).LastPx.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_resting_bracket_releases_the_amended_exits_only_after_entry(bool native)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { SupportContingentOrders = native });
        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1250, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m),
                sim.Px(95m), sim.Px(110m), entryPrice: sim.Px(99m), entryType: OrderType.Limit)))
            .At(1400, s => s.Modify(bracket!.Orders[2], price: sim.Px(106m)))
            .At(1450, s => s.Modify(bracket!.Orders[1], triggerPrice: sim.Px(96m)))
            .Quote(1500, 107m, 107.1m)
            .Quote(2000, 98.9m, 99m)
            .Quote(3000, 106.1m, 106.2m).Run();

        Assert.Equal(OrderStatus.Filled, bracket!.First.Status);
        Order take = bracket.Orders[2];
        Assert.Equal(sim.Px(96m), bracket.Orders[1].TriggerPrice);
        Assert.Equal(sim.Px(106m), take.Price);
        Assert.Equal(Scripted.Ms(3000), sim.SingleFill(take).EventTime);
        Assert.Single(take.Events.OfType<OrderAccepted>());
        Assert.Empty(take.Events.OfType<OrderModifyRejected>());
        if (native)
        {
            Assert.Equal(OrderStatus.Canceled, bracket.Orders[1].Status);
        }
    }

    [Fact]
    public void A_venue_without_native_sibling_management_still_releases_pending_children()
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions { SupportContingentOrders = false });
        OrderList? bracket = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1250, s => bracket = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m),
                sim.Px(95m), sim.Px(110m), entryPrice: sim.Px(99m), entryType: OrderType.Limit)))
            .Quote(2000, 98.9m, 99m)
            .Quote(3000, 110.1m, 110.2m).Run();

        Assert.Equal(OrderStatus.Filled, bracket!.First.Status);
        Assert.Equal(OrderStatus.Filled, bracket.Orders[2].Status);
    }

    [Fact]
    public void Mass_status_includes_accepted_children_with_their_stable_ids()
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? list = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1250, s => list = s.SubmitList(s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m),
                sim.Px(95m), sim.Px(110m), entryPrice: sim.Px(99m), entryType: OrderType.Limit)))
            .Quote(2000, 100m, 100.1m).Run();

        var reports = sim.Exchange.GenerateMassStatus().OrderReports;
        Assert.Equal(3, reports.Count);
        Assert.All(list!.Orders, order =>
        {
            var report = Assert.Single(reports, row => row.ClientOrderId == order.ClientOrderId);
            Assert.Equal(order.VenueOrderId, report.VenueOrderId);
            Assert.Equal(order.Contingency, report.Contingency);
            Assert.Equal(order.OrderListId, report.OrderListId);
        });
    }

    [Fact]
    public void Cancel_all_filters_held_exits_by_side()
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? orders = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1200, s =>
            {
                var parent = s.Orders.GenerateClientOrderId();
                var buy = s.Orders.GenerateClientOrderId();
                var sell = s.Orders.GenerateClientOrderId();
                var list = s.Orders.GenerateOrderListId();
                OrderParams Leg(ClientOrderId id, OrderSide side) => new()
                {
                    ModuleHostId = s.ModuleHostId, StrategyId = s.StrategyId, MarketKey = sim.Id,
                    ClientOrderId = id, Side = side, Quantity = sim.Qty(1m), OrderListId = list,
                    Contingency = id == parent ? ContingencyType.Oto : ContingencyType.None,
                    LinkedOrderIds = id == parent ? [buy, sell] : [],
                    ParentOrderId = id == parent ? null : parent,
                    InitId = Guid.NewGuid(), CreatedTime = s.Now,
                };
                orders = s.SubmitList(new OrderList(list, [
                    LimitOrder.Create(Leg(parent, OrderSide.Buy), sim.Px(99m)),
                    LimitOrder.Create(Leg(buy, OrderSide.Buy), sim.Px(98m)),
                    LimitOrder.Create(Leg(sell, OrderSide.Sell), sim.Px(101m))]));
            })
            .At(1400, s => s.CancelAll(sim.Id, OrderSide.Sell))
            .Quote(2000, 99.9m, 100m).Run();

        Assert.Equal(OrderStatus.Accepted, orders!.First.Status);
        Assert.Equal(OrderStatus.Accepted, orders.Orders[1].Status);
        Assert.Equal(OrderStatus.Canceled, orders.Orders[2].Status);
        Assert.Single(orders.Orders[2].Events.OfType<OrderCanceled>());
        Assert.Equal(0m, sim.Account.BalanceLocked(Currencies.BTC)!.Value.Amount);
    }

    [Theory]
    [InlineData(ContingencyType.Oco)]
    [InlineData(ContingencyType.Ouo)]
    public void A_first_fill_on_arrival_prevents_a_second_linked_execution(ContingencyType kind)
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? pair = null;
        sim.Quote(1000, 102m, 102.1m)
            .At(1300, s => pair = s.SubmitList(Contingent.SellExitPair(s, sim.Id, sim.Qty(1m), sim.Px(101m), sim.Px(99m), kind)))
            .Quote(2000, 98m, 98.1m).Run();

        Assert.Equal(OrderStatus.Filled, pair!.First.Status);
        Assert.Equal(OrderStatus.Canceled, pair.Orders[1].Status);
        Assert.Empty(sim.Fills(pair.Orders[1]));
        Assert.Empty(pair.Orders[1].Events.OfType<OrderAccepted>());
    }

    [Theory]
    [InlineData(ContingencyType.Oco)]
    [InlineData(ContingencyType.Ouo)]
    public void A_filled_stop_cannot_leave_its_native_target_executable_during_the_fill_callback(ContingencyType kind)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(2m, Currencies.BTC), new Money(1000m, Currencies.USDT)],
        });
        OrderList? pair = null;
        int? openDuringFill = null;
        sim.Engine.TradingRuntime.MessageBus.Subscribe("events.*", e =>
        {
            if (pair is not null && e is OrderFilled fill && fill.ClientOrderId == pair.Orders[1].ClientOrderId)
            {
                openDuringFill = sim.Exchange.OpenOrderCount;
                // A strategy sweeps its remaining offers to the bid after a stop execution.
                if (pair.First.IsOpen)
                {
                    sim.Strategy.Modify(pair.First, price: sim.Px(98m));
                }
            }
        });
        sim.Quote(1000, 100m, 100.1m)
            .At(1300, s => pair = s.SubmitList(Contingent.SellExitPair(s, sim.Id, sim.Qty(1m), sim.Px(101m), sim.Px(99m), kind)))
            .Quote(2000, 98m, 98.1m, size: 5m)
            .Run();

        Assert.Equal(sim.Px(98m), sim.SingleFill(pair!.Orders[1]).LastPx);
        Assert.Equal(1m, pair.Orders.Sum(o => o.FilledQuantity.Value));
        Assert.Equal(0, openDuringFill);
        Assert.Equal(OrderStatus.Canceled, pair.First.Status);
        Assert.Collection(sim.Events.Where(e => e is OrderFilled or OrderCanceled),
            e => Assert.IsType<OrderFilled>(e),
            e => Assert.IsType<OrderCanceled>(e));
        Assert.Equal(1m, sim.Balance(Currencies.BTC));
        Assert.Equal(0m, sim.Account.BalanceLocked(Currencies.BTC)!.Value.Amount);
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Theory]
    [InlineData(ContingencyType.Oco, false)]
    [InlineData(ContingencyType.Ouo, false)]
    [InlineData(ContingencyType.Oco, true)]
    public void Native_linked_orders_close_together_without_duplicate_events(ContingencyType kind, bool all)
    {
        using SimHarness sim = SimHarness.Spot();
        OrderList? pair = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1300, s => pair = s.SubmitList(Contingent.SellExitPair(s, sim.Id, sim.Qty(1m), sim.Px(101m), sim.Px(99m), kind)))
            .At(1400, s =>
            {
                if (all)
                {
                    s.CancelAll(sim.Id);
                }
                else
                {
                    s.Cancel(pair!.Orders[1]);
                }
            })
            .Quote(2000, 102m, 102.1m).Run();

        Assert.All(pair!.Orders, leg =>
        {
            Assert.Equal(OrderStatus.Canceled, leg.Status);
            Assert.Single(leg.Events.OfType<OrderCanceled>());
        });
    }

    [Theory]
    [InlineData(ContingencyType.Oco, 1)]
    [InlineData(ContingencyType.Ouo, 1)]
    [InlineData(ContingencyType.Oco, 2)]
    public void Cash_exit_pair_shares_inventory_but_cannot_sell_it_twice(ContingencyType kind, int size)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            StartingBalances = [new Money(size, Currencies.BTC), new Money(1000m, Currencies.USDT)],
        });
        OrderList? pair = null;
        decimal? locked = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1300, s => pair = s.SubmitList(Contingent.SellExitPair(s, sim.Id, sim.Qty(size), sim.Px(101m), sim.Px(99m), kind)))
            .At(1400, _ => locked = sim.Account.BalanceLocked(Currencies.BTC)?.Amount);
        if (size == 2)
        {
            sim.Quote(1500, 101.1m, 101.2m, 1m);
        }

        sim.Quote(2000, 98.9m, 99m).Run();
        Assert.Equal(size, locked);
        Assert.Equal(OrderStatus.Filled, pair!.Orders[1].Status);
        Assert.Equal(OrderStatus.Canceled, pair.First.Status);
        Assert.Equal(size, pair.Orders.Sum(o => o.FilledQuantity.Value));
        Assert.Equal(0m, sim.Balance(Currencies.BTC));
        Assert.Equal(0m, sim.Account.BalanceLocked(Currencies.BTC)!.Value.Amount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Neither_independent_nor_strategy_managed_sells_can_share_one_unit(bool linked)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            SupportContingentOrders = !linked,
            StartingBalances = [new Money(1m, Currencies.BTC), new Money(1000m, Currencies.USDT)],
        });
        OrderList? pair = null;
        sim.Quote(1000, 100m, 100.1m)
            .At(1200, s => pair = s.SubmitList(linked
                ? Contingent.SellExitPair(s, sim.Id, sim.Qty(1m), sim.Px(101m), sim.Px(99m))
                : s.Orders.CreateList([
                    s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(101m)),
                    s.Orders.Limit(sim.Id, OrderSide.Sell, sim.Qty(1m), sim.Px(102m))])))
            .Quote(2000, 104m, 105m)
            .Quote(3000, 96m, 97m).Run();

        Assert.All(pair!.Orders, o =>
        {
            Assert.True(o.Status is OrderStatus.Denied or OrderStatus.Rejected);
            Assert.Empty(sim.Fills(o));
        });
        Assert.Equal(1m, sim.Balance(Currencies.BTC));
    }
}
