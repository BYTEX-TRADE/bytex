using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Tests.Support;

namespace Bytex.Core.Tests.Adapters;

// A bracket's exits are held until the entry fills. Amending the resting entry left them at the size they were built
// with, so a larger entry went on mostly unprotected and a smaller one got exits larger than its position.
public sealed class HeldExitAmendmentTests
{
    [Theory]
    [InlineData("3.000")]
    [InlineData("0.400")]
    public void Held_exits_follow_an_amended_entry_quantity(string amended)
    {
        using TradingRuntimeHarness h = new();
        ProbeStrategy strategy = h.StartWithStrategy();
        OrderList bracket = strategy.Factory.BracketOrder(TestIds.BtcUsdt, OrderSide.Buy, Quantity.Parse("1.000"), Price.Parse("45000.00"),
            Price.Parse("55000.00"), entryPrice: Price.Parse("50000.00"), entryType: OrderType.Limit);
        Order entry = bracket.Orders[0];
        strategy.DoSubmitList(bracket);
        h.Accept(entry);
        strategy.DoModify(entry, Quantity.Parse(amended));
        h.Client.EmitUpdated(entry, amended);

        h.Client.EmitFilled(entry, "T-1", amended, "50000.00");

        Order[] exits = h.Client.Commands.OfType<SubmitOrder>().Select(c => c.Order).Where(o => o.ParentOrderId == entry.ClientOrderId).ToArray();
        Assert.Equal(2, exits.Length);
        Assert.All(exits, exit => Assert.Equal(Quantity.Parse(amended), exit.Quantity));
        // The size is part of the order's history, so it is still there when the order is loaded again.
        Assert.All(exits, exit => Assert.Equal(Quantity.Parse(amended), OrderUnpacker.FromEvents(exit.Events).Quantity));
    }

    [Fact]
    public void An_exit_built_at_its_own_size_keeps_it()
    {
        using TradingRuntimeHarness h = new();
        ProbeStrategy strategy = h.StartWithStrategy();
        LimitOrder entry = LimitOrder.Create(TestOrders.Params("ENTRY", TestIds.BtcUsdt, OrderSide.Buy, "1.000", contingency: ContingencyType.Oto), Price.Parse("50000.00"));
        LimitOrder half = LimitOrder.Create(TestOrders.Params("HALF", TestIds.BtcUsdt, OrderSide.Sell, "0.500", parent: entry.ClientOrderId, reduceOnly: true), Price.Parse("55000.00"));
        strategy.DoSubmitList(new OrderList(new OrderListId("OL-1"), [entry, half]));
        h.Accept(entry);
        strategy.DoModify(entry, Quantity.Parse("3.000"));
        h.Client.EmitUpdated(entry, "3.000");

        h.Client.EmitFilled(entry, "T-1", "3.000", "50000.00");

        Assert.Contains(h.Client.Commands.OfType<SubmitOrder>(), c => c.Order.ClientOrderId == half.ClientOrderId);
        Assert.Equal(Quantity.Parse("0.500"), half.Quantity);
    }
}
