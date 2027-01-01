using Bytex.Backtest.Tests.Support;
using Bytex.Core.Model;
using Bytex.Core.Model.Orders;

namespace Bytex.Backtest.Tests;

// A cancel-all sent from the entry's fill handler runs before the bracket's exits have been parked. It has to take
// them with it, or a stop the strategy believes it withdrew goes on working.
public sealed class AdmissionCancelAllTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(OrderSide.Sell)]
    public void A_cancel_all_from_the_fill_handler_of_an_entry_that_fills_on_arrival_cancels_the_exits(OrderSide? side)
    {
        using SimHarness sim = SimHarness.Perp();
        OrderList? bracket = null;
        bool sent = false;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s =>
            {
                s.Filled = _ =>
                {
                    if (!sent)
                    {
                        sent = true;
                        s.CancelAll(sim.Id, side);
                    }
                };
                bracket = s.Orders.BracketOrder(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95m), sim.Px(110m));
                s.SubmitList(bracket);
            })
            .Quote(2000, 94m, 94.1m)
            .Run();

        Assert.Equal(OrderStatus.Canceled, bracket!.Orders[1].Status);
        Assert.Equal(OrderStatus.Canceled, bracket.Orders[2].Status);
        Assert.True(bracket.Orders[1].FilledQuantity.IsZero);
    }

    // The legs of a list with no entry are placed one by one, and the later ones are just as much on their way.
    [Fact]
    public void A_cancel_all_from_the_first_legs_fill_handler_cancels_the_legs_not_yet_placed()
    {
        using SimHarness sim = SimHarness.Perp();
        OrderList? list = null;
        bool sent = false;
        sim.Quote(1000, 100m, 100.1m)
            .At(1500, s =>
            {
                s.Filled = _ =>
                {
                    if (!sent)
                    {
                        sent = true;
                        s.CancelAll(sim.Id);
                    }
                };
                list = s.Orders.CreateList([
                    s.Orders.Market(sim.Id, OrderSide.Buy, sim.Qty(1m)),
                    s.Orders.Limit(sim.Id, OrderSide.Buy, sim.Qty(1m), sim.Px(95m)),
                ]);
                s.SubmitList(list);
            })
            .Quote(2000, 94m, 94.1m)
            .Run();

        Assert.Equal(OrderStatus.Canceled, list!.Orders[1].Status);
        Assert.True(list.Orders[1].FilledQuantity.IsZero);
    }
}
