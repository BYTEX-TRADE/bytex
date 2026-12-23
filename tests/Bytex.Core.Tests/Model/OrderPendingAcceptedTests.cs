using Bytex.Core.Model;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using static Bytex.Core.Tests.Model.ModelFixtures;

namespace Bytex.Core.Tests.Model;

// A pending amend or cancel is answered by an OrderAccepted when the venue acknowledges the request. The order
// goes back to working, and an order that has filled in part is still PartiallyFilled: a direct
// PartiallyFilled -> Accepted step is illegal (see OrderStateMachineTests), and a rejected pending request
// already restores the previous status. Losing the fill on the accepted path would leave the strategy thinking
// the order never traded.
public class OrderPendingAcceptedTests
{
    /// <summary>A buy limit for 10 units, accepted and filled in part (4 filled, 6 leaves).</summary>
    private static LimitOrder PartiallyFilledOrder()
    {
        LimitOrder order = LimitOrder.Create(BtcParams(OrderSide.Buy, "10.000000"), Price.Parse("100.00"));
        order.Apply(Submitted(order, t: 1));
        order.Apply(Accepted(order, t: 2));
        order.Apply(Fill(order, "4.000000", "100.00", "T-1", t: 3));
        Assert.Equal(OrderStatus.PartiallyFilled, order.Status);
        return order;
    }

    [Fact]
    public void A_rejected_pending_request_restores_a_partly_filled_order()
    {
        LimitOrder order = PartiallyFilledOrder();
        order.Apply(PendingCancel(order, t: 4));
        order.Apply(CancelRejected(order, t: 5));

        Assert.Equal(OrderStatus.PartiallyFilled, order.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_accepted_pending_request_keeps_a_partly_filled_order_partly_filled(bool update)
    {
        LimitOrder order = PartiallyFilledOrder();
        order.Apply(update ? PendingUpdate(order, t: 4) : PendingCancel(order, t: 4));
        order.Apply(Accepted(order, t: 5));

        Assert.Equal(4m, order.FilledQuantity.Value);
        Assert.Equal(6m, order.LeavesQuantity.Value);
        Assert.Equal(OrderStatus.PartiallyFilled, order.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_accepted_pending_request_on_an_unfilled_order_is_accepted(bool update)
    {
        LimitOrder order = LimitOrder.Create(BtcParams(), Price.Parse("100.00"));
        order.Apply(Submitted(order, t: 1));
        order.Apply(Accepted(order, t: 2));
        order.Apply(update ? PendingUpdate(order, t: 3) : PendingCancel(order, t: 3));
        order.Apply(Accepted(order, t: 4));

        Assert.Equal(OrderStatus.Accepted, order.Status);
    }

    [Fact]
    public void A_partly_filled_order_can_complete_after_its_pending_request_is_accepted()
    {
        LimitOrder order = PartiallyFilledOrder();
        order.Apply(PendingUpdate(order, t: 4));
        order.Apply(Accepted(order, t: 5));
        order.Apply(Fill(order, "6.000000", "100.00", "T-2", t: 6));

        Assert.Equal(OrderStatus.Filled, order.Status);
        Assert.Equal(0m, order.LeavesQuantity.Value);
    }
}
