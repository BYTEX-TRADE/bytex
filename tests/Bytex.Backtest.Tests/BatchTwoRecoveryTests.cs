using System.Reflection;
using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest.Tests;

public sealed class BatchTwoRecoveryTests
{
    private static IReadOnlyList<Order> Recover(SimHarness fresh, SimulatedVenueSnapshot checkpoint)
    {
        var orders = fresh.Exchange.RestoreDurableState(checkpoint);
        foreach (var order in orders) { fresh.Engine.Cache.AddOrder(order); }
        return orders;
    }

    private static void StartIceberg(SimHarness sim)
    {
        sim.Quote(100, 99m, 101m).At(200, s =>
            s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(10), sim.Px(100), displayQuantity: sim.Qty(4))))
            .Trade(300, 100m, 1m, AggressorSide.Seller);
    }

    [Fact]
    public void Issue4039_CheckpointPreservesTheCurrentlyDisplayedSlice()
    {
        using var interrupted = SimHarness.Spot();
        StartIceberg(interrupted);
        interrupted.Run();
        using var fresh = SimHarness.Spot();
        var restored = Assert.Single(Recover(fresh, interrupted.Exchange.CaptureDurableState()));
        fresh.Quote(350, 99m, 101m).Trade(400, 100m, 4m, AggressorSide.Seller).Run();
        using var control = SimHarness.Spot();
        StartIceberg(control);
        control.Quote(350, 99m, 101m).Trade(400, 100m, 4m, AggressorSide.Seller).Run();
        var uninterrupted = Assert.Single(control.Engine.Cache.OrdersOpen());
        Assert.Equal(4m, uninterrupted.FilledQuantity.Value);
        Assert.Equal(uninterrupted.FilledQuantity, restored.FilledQuantity);
    }

    private static void StartCrossing(SimHarness sim)
    {
        sim.Quote(100, 99m, 100m, 1m).At(200, s =>
            s.Submit(s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(2), sim.Px(110))));
    }

    [Fact]
    public void Issue5978_RestoredCrossingRemainderKeepsItsTakerPriceAndRole()
    {
        using var interrupted = SimHarness.Spot();
        StartCrossing(interrupted);
        interrupted.Engine.Run(end: Scripted.Ms(201));
        using var fresh = SimHarness.Spot();
        var restored = Assert.Single(Recover(fresh, interrupted.Exchange.CaptureDurableState()));
        fresh.Quote(300, 99m, 100m, 3m).Run();
        using var control = SimHarness.Spot();
        StartCrossing(control);
        control.Quote(300, 99m, 100m, 3m).Run();
        var uninterrupted = Assert.Single(control.Engine.Cache.Orders());
        var expected = control.Fills(uninterrupted).Last();
        var actual = fresh.Fills(restored).Last();
        Assert.Equal((100m, LiquiditySide.Taker), (expected.LastPx.Value, expected.LiquiditySide));
        Assert.Equal((expected.LastPx, expected.LiquiditySide), (actual.LastPx, actual.LiquiditySide));
    }

    [Fact]
    public void Issue5982_RestoredMarketRemainderContinuesAtTheParticipationCap()
    {
        var options = new SimOptions { BarVolumeShare = .1m };
        using var first = SimHarness.Spot(options);
        first.Bar(100, 100, 100, 100, 100, 10).At(200, s => s.Submit(s.Orders.Market(first.Id, OrderSide.Buy, first.Qty(3)))).Engine.Run(end: Scripted.Ms(201));
        using var next = SimHarness.Spot(options);
        var order = Assert.Single(Recover(next, first.Exchange.CaptureDurableState()));
        next.Bar(300, 100, 100, 100, 100, 10).Bar(400, 100, 100, 100, 100, 10).Run();
        Assert.Equal(OrderStatus.Filled, order.Status);
        Assert.Equal(new[] { 1m, 1m, 1m }, next.Fills(order).Select(f => f.LastQty.Value));
    }

    [Fact]
    public void Issue5055_RecoveryReservesParkedNativeIdsAndRejectsAPopulatedVenue()
    {
        using var first = SimHarness.Spot();
        first.Quote(100, 99m, 100m).At(200, s => s.SubmitList(s.Orders.BracketOrder(first.Id, OrderSide.Buy,
            first.Qty(1), first.Px(70), first.Px(120), first.Px(90), entryType: OrderType.Limit))).Engine.Run(end: Scripted.Ms(201));
        var snapshot = first.Exchange.CaptureDurableState();
        Assert.Equal(2, snapshot.PendingChildren!.Count);
        Assert.Throws<InvalidDataException>(() => first.Exchange.RestoreDurableState(snapshot));
        using var next = SimHarness.Spot();
        Recover(next, snapshot with { VenueOrderCounter = 0 });
        Assert.DoesNotContain(next.Exchange.NextVenueOrderId(), snapshot.Orders.Select(o => o.NativeId));
    }

    private static SimHarness HedgeVenue() => SimHarness.Perp(new SimOptions { OmsType = OmsType.Hedging, BypassRisk = true });

    [Fact]
    public void Issue5156_OpposingRecoveredLegsCanBeClosedSeparately()
    {
        using var first = HedgeVenue();
        first.Quote(100, 100m, 100m)
            .At(200, s => s.Submit(s.Orders.Market(first.Id, OrderSide.Buy, first.Qty(2))))
            .At(300, s => s.Submit(s.Orders.Market(first.Id, OrderSide.Sell, first.Qty(2)))).Engine.Run(end: Scripted.Ms(301));
        var original = first.Exchange.GenerateMassStatus().PositionReports;
        var longId = Assert.Single(original, p => p.SignedQuantity == 2m).VenuePositionId;
        var shortId = Assert.Single(original, p => p.SignedQuantity == -2m).VenuePositionId;
        using var next = HedgeVenue();
        Recover(next, first.Exchange.CaptureDurableState());
        Assert.Equal(2, next.Exchange.GenerateMassStatus().PositionReports.Count);
        next.Quote(400, 100m, 100m).At(500, s => s.Submit(s.Orders.Market(next.Id, OrderSide.Sell, next.Qty(2)), longId)).Engine.Run(end: Scripted.Ms(501));
        var survivor = Assert.Single(next.Exchange.GenerateMassStatus().PositionReports);
        Assert.Equal((shortId, -2m), (survivor.VenuePositionId, survivor.SignedQuantity));
    }

    [Fact]
    public void Issue5992_FillTargetingRecoveredNamedLegIncreasesThatLeg()
    {
        using var first = HedgeVenue();
        first.Quote(100, 100m, 100m).At(200, s => s.Submit(s.Orders.Market(first.Id, OrderSide.Buy, first.Qty(1)))).Engine.Run(end: Scripted.Ms(201));
        var id = Assert.Single(first.Exchange.GenerateMassStatus().PositionReports).VenuePositionId;
        Assert.NotNull(id);
        using var next = HedgeVenue();
        Recover(next, first.Exchange.CaptureDurableState());
        next.Quote(300, 100m, 100m).At(400, s => s.Submit(s.Orders.Market(next.Id, OrderSide.Buy, next.Qty(1)), id)).Engine.Run(end: Scripted.Ms(401));
        var restored = Assert.Single(next.Exchange.GenerateMassStatus().PositionReports);
        Assert.Equal((id, 2m), (restored.VenuePositionId, restored.SignedQuantity));
    }

    [Fact]
    public void Issue4058_UnknownMarketAndUnaffordableOrdersLeaveNoNativeIndexEntries()
    {
        using var sim = SimHarness.Spot(new SimOptions { StartingBalances = [new Money(1, Currencies.USDT)], BypassRisk = true });
        var foreign = TestInstruments.EthSpot(sim.Instrument.Venue);
        Order? unknown = null, expensive = null;
        sim.Quote(100, 99m, 100m).At(200, s =>
        {
            unknown = s.Orders.Limit(foreign.Id, OrderSide.Buy, foreign.MakeQuantity(1), foreign.MakePrice(10));
            expensive = s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(2), sim.Px(99));
            foreach (var order in new[] { unknown, expensive })
            {
                sim.Engine.Cache.AddOrder(order);
                sim.Exchange.Submit(new SubmitOrder(order.ModuleHostId, order.StrategyId, order, null, null, null, Guid.NewGuid(), s.Now));
            }
        }).Quote(300, 99m, 100m).Run();
        Assert.Equal((OrderStatus.Rejected, OrderStatus.Rejected), (unknown!.Status, expensive!.Status));
        var index = (IReadOnlyDictionary<ClientOrderId, Order>)typeof(SimulatedExchange)
            .GetField("_orders", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(sim.Exchange)!;
        Assert.False(index.ContainsKey(unknown.ClientOrderId));
        Assert.False(index.ContainsKey(expensive.ClientOrderId));
    }

    [Fact]
    public void Cross_instrument_pending_oto_child_survives_durable_checkpoint_restore()
    {
        using var first = SimHarness.Spot();
        var eth = TestInstruments.EthSpot(first.Id.Venue);
        first.Engine.AddInstrument(eth);
        first.Engine.AddData([Scripted.Quote(eth, 100, 19.9m, 20.0m)]);
        OrderList? list = null;
        first.Quote(100, 99.9m, 100.0m).At(200, s =>
        {
            var parentId = s.Orders.GenerateClientOrderId();
            var childId = s.Orders.GenerateClientOrderId();
            var listId = s.Orders.GenerateOrderListId();
            var parent = LimitOrder.Create(new OrderParams
            {
                ModuleHostId = s.ModuleHostId, StrategyId = s.StrategyId, MarketKey = first.Id,
                ClientOrderId = parentId, Side = OrderSide.Buy, Quantity = first.Qty(1m), OrderListId = listId,
                Contingency = ContingencyType.Oto, LinkedOrderIds = [childId],
                InitId = Guid.NewGuid(), CreatedTime = s.Now,
            }, first.Px(90m));
            var child = MarketOrder.Create(new OrderParams
            {
                ModuleHostId = s.ModuleHostId, StrategyId = s.StrategyId, MarketKey = eth.Id,
                ClientOrderId = childId, Side = OrderSide.Buy, Quantity = eth.MakeQuantity(2m), OrderListId = listId,
                ParentOrderId = parentId,
                InitId = Guid.NewGuid(), CreatedTime = s.Now,
            });
            list = s.SubmitList(new OrderList(listId, [parent, child]));
        }).Engine.Run(end: Scripted.Ms(201));

        var snapshot = first.Exchange.CaptureDurableState();
        Assert.Single(snapshot.PendingChildren!);

        using var next = SimHarness.Spot();
        next.Engine.AddInstrument(eth);
        var restored = Recover(next, snapshot);
        Assert.Equal(2, restored.Count);

        next.Engine.AddData([Scripted.Quote(eth, 250, 19.9m, 20.0m)]);
        next.Quote(300, 89.9m, 90.0m).Quote(400, 90.0m, 90.1m).Run();

        Order restoredChild = Assert.Single(restored, o => o.ClientOrderId == list!.Orders[1].ClientOrderId);
        Assert.Equal(OrderStatus.Filled, restoredChild.Status);
        Assert.Equal(eth.MakeQuantity(2m), restoredChild.FilledQuantity);
    }
}
