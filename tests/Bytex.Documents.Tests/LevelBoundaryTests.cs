using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

public sealed class LevelBoundaryTests
{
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

    private static Dictionary<string, object?> Command(decimal from = 90m) => new()
    {
        ["enable"] = true, ["trigger"] = true, ["from"] = from, ["to"] = from + 10m, ["quantity"] = 2m,
    };

    [Theory]
    [InlineData("act.dca")]
    [InlineData("act.ladder")]
    public void Count_a_completed_level_once_across_partial_fills(string type)
    {
        using NodeHarness h = Started();
        h.Open(1m, 100m);
        var settings = new { levels = 2, count = 2, firstStep = new { unit = "percent", value = 1m } };
        var node = h.Create(type, settings);
        h.Eval(node, 1, Command());
        Assert.Equal(2, h.Orders.Count);
        Order order = h.Orders[0];
        h.Execute(node, order, .4m, 90m);
        Assert.Equal(0m, h.Eval(node, 2)["filledCount"]);
        h.Execute(node, order, .6m, 90m);
        Assert.Equal(1m, h.Eval(node, 3)["filledCount"]);
        Assert.Equal(1m, h.Eval(node, 4)["filledCount"]);
    }

    [Theory]
    [InlineData("act.dca")]
    [InlineData("act.ladder")]
    public void Restart_preserves_the_outstanding_level_and_completed_count(string type)
    {
        using NodeHarness h = Started();
        h.Open(1m, 100m);
        var settings = new { levels = 2, count = 2, firstStep = new { unit = "percent", value = 1m } };
        var node = h.Create(type, settings);
        h.Eval(node, 1, Command());
        h.Execute(node, h.Orders[0], 1m, 99m);
        h.Eval(node, 2);
        node = h.Restart(node, type, settings);
        var result = h.Eval(node, 3, Command());
        Assert.Equal(1m, result["filledCount"]);
        Assert.Equal(true, result["working"]);
        Assert.Equal(2, h.Orders.Count);
        if (type == "act.dca")
        {
            Assert.Equal(h.Orders[1].Price, result["nextPrice"]);
        }
    }

    [Fact]
    public void Next_safety_price_advances_and_old_rungs_are_cancelled_on_replacement()
    {
        using NodeHarness h = Started();
        var p = h.Open(1m, 100m);
        var node = h.Create("act.dca", new { count = 2, firstStep = new { unit = "percent", value = 1m } });
        h.Eval(node, 1, Command());
        h.Execute(node, h.Orders[0], 1m, 99m);
        var next = h.Eval(node, 2);
        Assert.Equal(98.5m, Assert.IsType<Price>(next["nextPrice"]).Value);
        h.Change(p, -1m, 100m);
        h.Open(1m, 105m);
        Assert.Equal(false, h.Eval(node, 3)["working"]);
        Assert.Same(h.Orders[1], Assert.Single(h.Canceled));
    }

    [Fact]
    public void A_submitted_safety_order_over_the_cap_is_canceled_on_acceptance_before_another_frame()
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var node = h.Create("act.dca", new { count = 2, volumeScale = 1m, maxTotalSize = 3m });
        var accept = h.OnSubmit!;
        h.OnSubmit = order =>
        {
            if (h.Orders.Count == 1)
            {
                accept(order);
                return;
            }

            order.Apply(new OrderSubmitted(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                new AccountId("SIM-001"), Guid.NewGuid(), default, default));
            h.Store.UpdateOrder(order);
        };
        h.Eval(node, 1, Command());
        Order far = h.Orders[1];
        h.Change(position, 1m, 100m, node);
        Assert.Equal(OrderStatus.Submitted, far.Status);
        Assert.Empty(h.Canceled);

        accept(far);
        ((IOrderEventObserver)node).OnOrderEvent(far.LastEvent);
        Assert.Same(far, Assert.Single(h.Canceled));
        Assert.Equal(OrderStatus.Accepted, far.Status);

        // The coordinator records a local request before the venue answers. It can still fill.
        h.Store.UpdateOrderPendingCancelLocal(far);
        Assert.Equal(2m, h.Eval(node, 2)["remaining"]);
        Assert.Single(h.Canceled);
        h.Cancel(node, far);
        Assert.Equal(OrderStatus.Canceled, far.Status);
        Assert.False(h.Cache.IsOrderPendingCancelLocal(far.ClientOrderId));
        Assert.Equal(1m, h.Eval(node, 3)["remaining"]);
    }

    [Fact]
    public void A_local_cancel_still_reserves_the_rung_until_the_venue_answers()
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var node = h.Create("act.dca", new { count = 2, volumeScale = 1m, maxTotalSize = 3m });
        h.Eval(node, 1, Command());
        h.Store.UpdateOrderPendingCancelLocal(h.Orders[0]);

        h.Change(position, 1m, 100m, node);
        Assert.Same(h.Orders[1], Assert.Single(h.Canceled));
        Assert.True(h.Orders[0].IsOpen);
    }

    [Fact]
    public void A_partial_safety_fill_counts_only_its_leaves_against_the_cap()
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var node = h.Create("act.dca", new { count = 2, volumeScale = 1m, maxTotalSize = 3m });
        h.Eval(node, 1, Command());
        Order near = h.Orders[0];
        h.Execute(node, near, .4m, 99m);
        h.Change(position, .4m, 99m, node);
        Assert.Equal(.6m, near.LeavesQuantity.Value);
        Assert.Empty(h.Canceled); // 1.4 held + 0.6 near + 1 far fits exactly.

        h.Change(position, 1m, 100m, node);
        Assert.Same(h.Orders[1], Assert.Single(h.Canceled));
        Assert.Equal(OrderStatus.PartiallyFilled, near.Status);
        Assert.Equal(3m, position.Quantity.Value + near.LeavesQuantity.Value);
    }

    [Fact]
    public void A_rejected_safety_order_does_not_consume_the_budget_for_later_rungs()
    {
        using NodeHarness h = Started();
        h.Open(1m, 100m);
        var node = h.Create("act.dca", new { count = 2, firstStep = new { value = 1m }, maxTotalSize = 2m, volumeScale = 1m });
        var accept = h.OnSubmit!;
        h.OnSubmit = order =>
        {
            if (h.Orders.Count != 1)
            {
                accept(order);
                return;
            }

            var reject = new OrderRejected(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                new AccountId("SIM-001"), "post only", Guid.NewGuid(), default, default);
            order.Apply(reject);
            h.Store.UpdateOrder(order);
            ((IOrderEventObserver)node).OnOrderEvent(reject);
        };
        var result = h.Eval(node, 1, Command());
        Assert.Equal(2, h.Orders.Count);
        Assert.Equal(1m, result["remaining"]);
        Assert.Equal(98.5m, Assert.IsType<Price>(result["nextPrice"]).Value);
    }

    [Fact]
    public void Grid_turns_over_only_after_complete_entry_and_exit()
    {
        using NodeHarness h = Started();
        var grid = h.Create("act.grid", new { levels = 2, sizePerLevel = 1m });
        h.Eval(grid, 1, Command());
        h.Execute(grid, h.Orders[1], .5m, 100m);
        Assert.Equal(false, h.Eval(grid, 2, Command())["filled"]);
        Assert.Equal(2, h.Orders.Count);
        h.Execute(grid, h.Orders[1], .5m, 100m);
        Assert.Equal(true, h.Eval(grid, 3, Command())["filled"]);
        Assert.Equal(3, h.Orders.Count);
        h.Execute(grid, h.Orders[2], .5m, 100.5m);
        Assert.Equal(0m, h.Eval(grid, 4, Command())["roundTrips"]);
        Assert.Equal(3, h.Orders.Count);
        h.Execute(grid, h.Orders[2], .5m, 100.5m);
        Assert.Equal(1m, h.Eval(grid, 5, Command())["roundTrips"]);
        Assert.Equal(4, h.Orders.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Closed_grid_orders_are_removed_even_after_restart(bool exit)
    {
        using NodeHarness h = Started();
        var settings = new { levels = 2, sizePerLevel = 1m };
        var grid = h.Create("act.grid", settings);
        h.Eval(grid, 1, Command());
        if (exit)
        {
            h.Execute(grid, h.Orders[1], 1m, 100m);
            h.Eval(grid, 2, Command());
        }

        var recovered = h.Restart(grid, "act.grid", settings);
        h.Cancel(grid, h.Orders[0]);
        h.Cancel(grid, h.Orders[^1]);
        var result = h.Eval(recovered, 3, Command());
        Assert.Equal(0m, result["levels"]);
        Assert.Equal(false, result["armed"]);
        Assert.Equal(2m, h.Eval(recovered, 4, Command())["levels"]);
    }

    [Fact]
    public void Leaving_a_phase_cancels_the_grid_and_allows_a_different_range()
    {
        using NodeHarness h = Started();
        var grid = h.Create("act.grid", new { levels = 2, sizePerLevel = 1m });
        h.Eval(grid, 1, Command());
        var phases = Assert.IsAssignableFrom<IPhaseAware>(grid);
        phases.OnPhaseExited();
        Assert.Equal(h.Orders, h.Canceled);
        phases.OnPhaseEntered();
        h.Eval(grid, 2, Command(110m));
        Assert.Equal(4, h.Orders.Count);
        Assert.Equal(110m, h.Orders[2].Price?.Value);
    }

    [Fact]
    public void Scale_out_recovers_a_fill_observed_only_by_the_cache()
    {
        using NodeHarness h = Started();
        h.Open(2m, 100m);
        var original = h.Create("act.scaleOut");
        h.Eval(original, 1, Command());
        var restored = h.Restart(original, "act.scaleOut");
        h.Execute(original, Assert.Single(h.Orders), 1m, 100m);
        Assert.Equal(true, h.Eval(restored, 2)["filled"]);
        Assert.Equal(false, h.Eval(restored, 3)["filled"]);
    }

    [Fact]
    public void Restored_scale_out_avoids_a_second_in_flight_reduction()
    {
        using NodeHarness h = Started();
        h.Open(2m, 100m);
        var node = h.Create("act.scaleOut");
        h.Eval(node, 1, Command());
        var restored = h.Restart(node, "act.scaleOut");
        h.Eval(restored, 2, Command());
        Order order = Assert.Single(h.Orders);
        h.Execute(restored, order, 1m, 100m);
        Assert.Equal(true, h.Eval(restored, 3)["filled"]);
        h.Eval(restored, 4, Command());
        Assert.Equal(2, h.Orders.Count);
    }
}
