using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;

namespace Bytex.Backtest.Tests;

// A bracket's exits are accepted work from the moment the list is taken. Setting the stop from the price the entry
// actually got is done in the entry's fill handler, which runs before the exits have been parked.
public sealed class AdmissionAmendTests
{
    [Fact]
    public void A_stop_can_be_amended_from_the_fill_handler_of_an_entry_that_fills_on_arrival()
    {
        using SimHarness sim = SimHarness.Perp();
        OrderList? bracket = null;
        bool amended = false;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s =>
            {
                s.Filled = _ =>
                {
                    if (!amended)
                    {
                        amended = true;
                        s.Modify(bracket!.Orders[1], triggerPrice: sim.Px(98m));
                    }
                };
                bracket = s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95m), sim.Px(110m));
                s.SubmitList(bracket);
            })
            .Quote(2000, 97.5m, 97.6m)
            .Run();

        Order stop = bracket!.Orders[1];
        Assert.Empty(stop.Events.OfType<OrderModifyRejected>());
        Assert.Equal(sim.Px(98m), stop.TriggerPrice);
        Assert.Equal(sim.Px(97.5m), sim.SingleFill(stop).LastPx);
    }

    // An exit that has just been accepted is already parked, so what its handler sends must not be kept waiting.
    [Fact]
    public void An_amendment_and_a_cancel_from_the_exits_own_accept_handler_apply_in_the_order_sent()
    {
        using SimHarness sim = SimHarness.Perp();
        OrderList? bracket = null;
        bool sent = false;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s =>
            {
                s.Accepted = accepted =>
                {
                    if (!sent && accepted.ClientOrderId == bracket!.Orders[1].ClientOrderId)
                    {
                        sent = true;
                        s.Modify(bracket.Orders[1], triggerPrice: sim.Px(96m));
                        s.Cancel(bracket.Orders[1]);
                    }
                };
                bracket = s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95m), sim.Px(110m),
                    entryPrice: sim.Px(99m), entryType: OrderType.Limit);
                s.SubmitList(bracket);
            })
            .Quote(2000, 100m, 100.1m)
            .Run();

        Order stop = bracket!.Orders[1];
        Assert.Empty(stop.Events.OfType<OrderModifyRejected>());
        Assert.Equal(sim.Px(96m), stop.TriggerPrice);
        Assert.Equal(OrderStatus.Canceled, stop.Status);
    }
}
