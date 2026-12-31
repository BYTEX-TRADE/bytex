using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

// Why: a grid level that has bought something owes that inventory a take-profit. An order can end without completing -
// an entry cancelled or expired part way, a day exit left at the session's end - and the level still holds what filled.
public sealed class GridHeldLevelTests
{
    private static readonly object Settings = new { levels = 2, sizePerLevel = 1m };

    private static Dictionary<string, object?> Command() => new() { ["enable"] = true, ["from"] = 90m, ["to"] = 100m };

    private static NodeHarness Started()
    {
        NodeHarness h = new();
        h.OnSubmit = order =>
        {
            order.Apply(new OrderAccepted(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                new VenueOrderId("ack-" + order.ClientOrderId.Value), new AccountId("SIM-001"), Guid.NewGuid(), default, default));
            h.Store.UpdateOrder(order);
        };
        return h;
    }

    private static void Expire(NodeHarness h, INodeEvaluator node, Order order)
    {
        OrderExpired e = new(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, null, null, Guid.NewGuid(), default, default);
        order.Apply(e);
        h.Store.UpdateOrder(order);
        ((IOrderEventObserver)node).OnOrderEvent(e);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_entry_that_ends_part_filled_takes_the_profit_on_what_filled(bool expired)
    {
        using NodeHarness h = Started();
        INodeEvaluator node = h.Create("act.grid", Settings);
        h.Eval(node, 1, Command());
        Order entry = h.Orders[1];

        h.Execute(node, entry, .4m, 100m);
        if (expired) { Expire(h, node, entry); } else { h.Cancel(node, entry); }
        h.Eval(node, 2, Command());
        h.Eval(node, 3, Command());

        Order exit = Assert.Single(h.Orders.Skip(2));
        Assert.Equal(OrderSide.Sell, exit.Side);
        Assert.Equal(.4m, exit.Quantity.Value);
        Assert.Equal(100.50m, exit.Price!.Value.Value);
        Assert.True(exit.IsReduceOnly);

        // Turning over what it held arms the level again at its full size.
        h.Execute(node, exit, .4m, 100.50m);
        Assert.Equal(1m, h.Eval(node, 4, Command())["roundTrips"]);
        Assert.Equal((OrderSide.Buy, 1m), (h.Orders[^1].Side, h.Orders[^1].Quantity.Value));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.3)]
    public void An_expired_exit_is_placed_again_for_what_the_level_still_holds(double filledFirst)
    {
        decimal filled = (decimal)filledFirst;
        using NodeHarness h = Started();
        INodeEvaluator node = h.Create("act.grid", Settings);
        h.Eval(node, 1, Command());
        h.Execute(node, h.Orders[1], 1m, 100m);
        h.Eval(node, 2, Command());
        Order exit = h.Orders[2];

        if (filled > 0m) { h.Execute(node, exit, filled, 100.50m); }
        Expire(h, node, exit);
        var result = h.Eval(node, 3, Command());

        Order again = Assert.Single(h.Orders.Skip(3));
        Assert.Equal((OrderSide.Sell, 1m - filled), (again.Side, again.Quantity.Value));
        Assert.Equal(100.50m, again.Price!.Value.Value);
        Assert.Equal(2m, result["levels"]);
    }

    [Fact]
    public void An_expired_entry_is_placed_again_while_another_level_holds()
    {
        using NodeHarness h = Started();
        INodeEvaluator node = h.Create("act.grid", Settings);
        h.Eval(node, 1, Command());
        Order lower = h.Orders[0];
        h.Execute(node, h.Orders[1], 1m, 100m);
        h.Eval(node, 2, Command());
        Order exit = h.Orders[2];

        // The session ends: the empty level's entry and the held level's exit both expire.
        Expire(h, node, lower);
        Expire(h, node, exit);
        var result = h.Eval(node, 3, Command());

        Assert.Equal(2m, result["levels"]);
        Assert.Equal([(OrderSide.Buy, 90m), (OrderSide.Sell, 100.50m)],
            h.Orders.Skip(3).Select(o => (o.Side, o.Price!.Value.Value)));
    }

    [Fact]
    public void A_fill_after_the_cancel_replaces_the_exit_instead_of_adding_one()
    {
        using NodeHarness h = Started();
        INodeEvaluator node = h.Create("act.grid", Settings);
        h.Eval(node, 1, Command());
        Order entry = h.Orders[1];
        h.Execute(node, entry, .4m, 100m);
        h.Cancel(node, entry);
        h.Eval(node, 2, Command());
        Order partial = h.Orders[2];

        h.Execute(node, entry, .6m, 100m);
        h.Eval(node, 3, Command());

        Assert.Same(partial, Assert.Single(h.Canceled));
        Assert.Equal(1m, Assert.Single(h.Orders.Skip(3)).Quantity.Value);
    }
}
