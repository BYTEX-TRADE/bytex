using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;

namespace Bytex.Backtest.Tests;

// Why: the cancellation of a linked exit is caused by the other exit filling, and strategies act on it. Announced before
// that fill, it shows them a position the venue has already closed, and what they fill from there is booked ahead of the
// execution that came first: the venue and the cache then disagree about what is held.
public sealed class LinkedExitEventOrderTests
{
    [Fact]
    public void An_entry_made_when_the_sibling_is_cancelled_follows_the_exit_that_cancelled_it()
    {
        using SimHarness sim = SimHarness.Perp();
        OrderList? bracket = null;
        bool entered = false;
        sim.Engine.TradingRuntime.MessageBus.Subscribe("events.*", item =>
        {
            if (!entered && item is OrderCanceled canceled && canceled.ClientOrderId == bracket?.Orders[1].ClientOrderId)
            {
                entered = true;
                sim.Strategy.Submit(sim.Strategy.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m)));
            }
        });

        sim.Quote(1000, 99.9m, 100m)
            .At(1200, strategy =>
            {
                bracket = strategy.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(90m), sim.Px(110m));
                strategy.SubmitList(bracket);
            })
            .Quote(2100, 111m, 111.1m).Run();

        Assert.True(entered);
        Assert.Single(sim.Events.OfType<PositionClosed>());
        Position position = Assert.Single(sim.Engine.Cache.PositionsOpen());
        Assert.Equal(1m, position.Quantity.Value);
        Assert.Equal(111.1m, position.AvgPxOpen);
    }

    [Theory]
    [InlineData(ContingencyType.Oco, 0)]
    [InlineData(ContingencyType.Ouo, 0)]
    [InlineData(ContingencyType.Oco, 100)]
    public void A_sibling_cancelled_by_hand_from_the_fill_callback_is_not_reported_as_unknown(ContingencyType kind, int cancelLatencyMs)
    {
        using SimHarness sim = SimHarness.Spot(new SimOptions
        {
            LatencyModel = new LatencyModel(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.FromMilliseconds(cancelLatencyMs)),
        });
        OrderList? pair = null;
        sim.Engine.TradingRuntime.MessageBus.Subscribe("events.*", item =>
        {
            if (item is OrderFilled filled && filled.ClientOrderId == pair?.Orders[1].ClientOrderId)
            {
                sim.Strategy.Cancel(pair!.First);
            }
        });

        sim.Quote(1000, 100m, 100.1m)
            .At(1300, strategy => pair = strategy.SubmitList(Contingent.SellExitPair(strategy, sim.Id, sim.Qty(1m), sim.Px(101m), sim.Px(99m), kind)))
            .Quote(2000, 98m, 98.1m)
            .Quote(3000, 98m, 98.1m).Run();

        Assert.Equal(OrderStatus.Canceled, pair!.First.Status);
        Assert.Single(pair.First.Events.OfType<OrderCanceled>());
        Assert.Empty(sim.Events.OfType<OrderCancelRejected>());
    }
}
