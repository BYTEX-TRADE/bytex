using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class OrderListRoutingTests
{
    [Fact]
    public void Market_orders_in_one_list_fill_at_their_own_asks_and_charge_the_correct_balance()
    {
        using SimHarness sim = SimHarness.Spot();
        CurrencyPair eth = TestInstruments.EthSpot(TestInstruments.Sim);
        sim.Engine.AddInstrument(eth);
        sim.Engine.AddData([Scripted.Quote(eth, 1000, 2499m, 2500m)]);
        OrderList? list = null;

        sim.Quote(1000, 49_999m, 50_000m)
            .At(1500, s => list = s.SubmitList(s.Orders.CreateList([
                s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m)),
                s.Orders.Market(eth.Id, OrderSide.Buy, eth.MakeQuantity(1m)),
            ])))
            .Quote(2000, 49_999m, 50_000m)
            .Run();

        Assert.Equal(50_000m, list!.First.AvgPx);
        Assert.Equal(2500m, list.Orders[1].AvgPx);
        // Both buys pay the 0.2% taker fee on their own notional.
        Assert.Equal(1_000_000m - (50_000m + 2500m) * 1.002m, sim.Balance(Currencies.USDT));
    }

    [Fact]
    public void A_resting_limit_in_a_list_fills_when_its_own_market_crosses()
    {
        using SimHarness sim = SimHarness.Spot();
        CurrencyPair eth = TestInstruments.EthSpot(TestInstruments.Sim);
        sim.Engine.AddInstrument(eth);
        sim.Engine.AddData([Scripted.Quote(eth, 1000, 2499m, 2500m), Scripted.Quote(eth, 2000, 2488m, 2489m)]);
        OrderList? list = null;

        sim.Quote(1000, 49_999m, 50_000m)
            .At(1500, s => list = s.SubmitList(s.Orders.CreateList([
                s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(49_000m)),
                s.Orders.Limit(eth.Id, OrderSide.Buy, eth.MakeQuantity(1m), eth.MakePrice(2490m)),
            ])))
            .Run();

        Assert.Equal(OrderStatus.Accepted, list!.First.Status);
        Assert.Equal(OrderStatus.Filled, list.Orders[1].Status);
        Assert.Equal(Scripted.Ms(2000), sim.SingleFill(list.Orders[1]).EventTime);
    }

    [Fact]
    public void A_leg_from_another_venue_rejects_the_list_before_any_order_trades()
    {
        using SimHarness sim = SimHarness.Spot();
        CurrencyPair eth = TestInstruments.EthSpot(TestInstruments.Alt);
        sim.Engine.AddInstrument(eth);
        sim.Engine.AddVenue(new SimulatedVenueConfig { Venue = TestInstruments.Alt, StartingBalances = [new Money(5000m, Currencies.USDT)] });
        OrderList? list = null;

        sim.Quote(1000, 49_999m, 50_000m)
            .At(1500, s => list = s.SubmitList(s.Orders.CreateList([
                s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m)),
                s.Orders.Limit(eth.Id, OrderSide.Buy, eth.MakeQuantity(1m), eth.MakePrice(2490m)),
            ])))
            .Quote(2000, 49_999m, 50_000m)
            .Run();

        Assert.Empty(sim.Positions);
        Assert.All(list!.Orders, order => Assert.Equal(OrderStatus.Rejected, order.Status));
        Assert.Equal(0, sim.Exchange.OpenOrderCount);
    }

    [Fact]
    public void An_immediately_triggered_child_trades_on_its_own_market()
    {
        using SimHarness sim = SimHarness.Spot();
        CurrencyPair eth = TestInstruments.EthSpot(TestInstruments.Sim);
        sim.Engine.AddInstrument(eth);
        sim.Engine.AddData([Scripted.Quote(eth, 1000, 2499m, 2500m)]);
        OrderList? list = null;

        sim.Quote(1000, 49_999m, 50_000m)
            .At(1500, s =>
            {
                OrderListId listId = s.Orders.GenerateOrderListId();
                ClientOrderId childId = s.Orders.GenerateClientOrderId();
                OrderParams parent = new()
                {
                    ModuleHostId = s.ModuleHostId, StrategyId = s.StrategyId, OrderListId = listId,
                    MarketKey = sim.Id, Side = OrderSide.Sell, Quantity = sim.Qty(1m),
                    ClientOrderId = s.Orders.GenerateClientOrderId(), Contingency = ContingencyType.Oto,
                    LinkedOrderIds = [childId], InitId = Guid.NewGuid(), CreatedTime = s.Now,
                };
                OrderParams child = parent with
                {
                    MarketKey = eth.Id, Side = OrderSide.Buy, Quantity = eth.MakeQuantity(1m),
                    ClientOrderId = childId, ParentOrderId = parent.ClientOrderId,
                    Contingency = ContingencyType.None, LinkedOrderIds = [], InitId = Guid.NewGuid(),
                };
                list = s.SubmitList(new OrderList(listId, [MarketOrder.Create(parent), MarketOrder.Create(child)]));
            })
            .Quote(2000, 49_999m, 50_000m)
            .Run();

        Assert.Equal(49_999m, list!.First.AvgPx);
        Assert.Equal(2500m, list.Orders[1].AvgPx);
    }
}
