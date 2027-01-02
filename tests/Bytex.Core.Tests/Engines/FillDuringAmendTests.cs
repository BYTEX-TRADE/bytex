using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Engines;

// Why: a venue's user stream often reports trades on an amended order before the reply to the amendment arrives. A trade
// that takes the order past its old size proves the larger size is in force; closing the order at the old size loses
// every later trade, and whatever is still resting at the venue can no longer be cancelled.
public class FillDuringAmendTests
{
    private static LimitOrder Amending(ExecHarness h, string quantity)
    {
        LimitOrder order = h.SubmitAndAccept(TestOrders.Limit("O-1", TestIds.BtcUsdt, OrderSide.Buy, "1.000", "50000.00"));
        h.Bus.Send(Endpoints.OrderCoordinatorExecute, new ModifyOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, Quantity.Parse(quantity), null, null, null, Guid.NewGuid(), h.Clock.Timestamp));
        h.Engine.Process(TestEvents.PendingUpdate(order));
        return order;
    }

    private static decimal Held(ExecHarness h) => h.Cache.PositionsOpen(marketKey: TestIds.BtcUsdt).Sum(p => p.SignedQuantity);

    [Fact]
    public void Trades_on_the_larger_size_are_all_booked_when_they_beat_the_amendment_reply()
    {
        ExecHarness h = new();
        LimitOrder order = Amending(h, "2.000");

        h.Engine.Process(TestEvents.Filled(order, "T-1", "0.800", "50000.00"));
        h.Engine.Process(TestEvents.Filled(order, "T-2", "0.700", "50000.00"));
        h.Engine.Process(TestEvents.Filled(order, "T-3", "0.500", "50000.00"));
        h.Engine.Process(TestEvents.Updated(order, "2.000", "50000.00"));

        Assert.Equal(Quantity.Parse("2.000"), order.Quantity);
        Assert.Equal(Quantity.Parse("2.000"), order.FilledQuantity);
        Assert.Equal(OrderStatus.Filled, order.Status);
        Assert.Equal(2.000m, Held(h));
    }

    [Fact]
    public void An_order_filled_past_its_old_size_keeps_working_the_rest_of_the_new_size()
    {
        ExecHarness h = new();
        LimitOrder order = Amending(h, "2.000");

        h.Engine.Process(TestEvents.Filled(order, "T-1", "1.200", "50000.00"));

        Assert.Equal(OrderStatus.PartiallyFilled, order.Status);
        Assert.Equal(Quantity.Parse("2.000"), order.Quantity);
        Assert.Equal(Quantity.Parse("0.800"), order.LeavesQuantity);
        Assert.Equal(["OrderSubmitted", "OrderAccepted", "OrderPendingUpdate", "OrderUpdated", "OrderFilled"], h.OrderEvents.TypeNames);
    }

    [Fact]
    public void A_later_price_amendment_does_not_forget_the_larger_size_still_awaiting_an_answer()
    {
        ExecHarness h = new();
        LimitOrder order = Amending(h, "2.000");
        h.Engine.Process(TestEvents.Filled(order, "T-1", "0.500", "50000.00"));
        h.Bus.Send(Endpoints.OrderCoordinatorExecute, new ModifyOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, null, Price.Parse("50100.00"), null, null, Guid.NewGuid(), h.Clock.Timestamp));

        h.Engine.Process(TestEvents.Filled(order, "T-2", "0.700", "50000.00"));

        Assert.Equal(OrderStatus.PartiallyFilled, order.Status);
        Assert.Equal(Quantity.Parse("2.000"), order.Quantity);
        Assert.Equal(1.200m, Held(h));
    }

    [Fact]
    public void A_fill_of_the_old_size_while_an_amendment_is_pending_still_fills_the_order()
    {
        ExecHarness h = new();
        LimitOrder order = Amending(h, "2.000");

        h.Engine.Process(TestEvents.Filled(order, "T-1", "1.000", "50000.00"));

        Assert.Equal(OrderStatus.Filled, order.Status);
        Assert.Equal(Quantity.Parse("1.000"), order.Quantity);
    }

    [Fact]
    public void A_refused_amendment_leaves_the_old_size_in_force()
    {
        ExecHarness h = new();
        LimitOrder order = Amending(h, "2.000");
        h.Engine.Process(new OrderModifyRejected(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
            order.VenueOrderId, order.AccountId, "refused", Guid.NewGuid(), h.Clock.Timestamp, h.Clock.Timestamp));

        h.Engine.Process(TestEvents.Filled(order, "T-1", "1.200", "50000.00"));

        Assert.Equal(OrderStatus.Filled, order.Status);
        Assert.Equal(Quantity.Parse("1.000"), order.Quantity);
    }
}
