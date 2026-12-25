using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

public class OrderBoundaryTests
{
    [Theory]
    [InlineData("act.order", "quantity")]
    [InlineData("act.bracket", "quantity")]
    [InlineData("act.ladder", "quantity")]
    [InlineData("act.order", "price")]
    public void Missing_wired_inputs_cannot_trigger_defaults(string type, string port)
    {
        using NodeHarness h = new();
        var node = h.Create(type, new { orderType = "limit" }, [port]);
        h.Eval(node, 1, new()
        {
            ["trigger"] = true, ["stop"] = 90m, ["target"] = 110m,
            ["from"] = 90m, ["to"] = 100m, [port] = null,
        });
        Assert.Empty(h.Orders);
    }

    [Fact]
    public void Unavailable_signal_input_does_not_publish_a_constant()
    {
        using NodeHarness h = new();
        var node = h.Create("act.signal", new { value = 5m }, ["value"]);
        var values = h.Eval(node, 1, new() { ["trigger"] = true, ["value"] = null });
        Assert.Empty(h.Signals);
        Assert.Equal(false, values["done"]);
        h.Eval(node, 2, new() { ["trigger"] = false });
        h.Eval(node, 3, new() { ["trigger"] = true, ["value"] = 0m });
        Assert.Equal(0m, Assert.Single(h.Signals));
    }

    [Fact]
    public void Bracket_skips_quantity_below_size_step()
    {
        using NodeHarness h = new();
        var node = h.Create("act.bracket");
        var v = h.Eval(node, 1, new() { ["trigger"] = true, ["stop"] = 90m, ["target"] = 110m, ["quantity"] = 1e-8m });
        Assert.Equal(false, v["submitted"]);
        Assert.Empty(h.Orders);
    }

    [Fact]
    public void Unfilled_bracket_cannot_be_submitted_twice()
    {
        using NodeHarness h = new();
        var node = h.Create("act.bracket");
        for (int i = 1; i <= 3; i++)
        {
            h.Eval(node, i, new() { ["trigger"] = i != 2, ["entry"] = 95m, ["stop"] = 90m, ["target"] = 110m });
        }

        Assert.Equal(3, h.Orders.Count);
    }

    [Theory]
    [InlineData("stopMarket", false)]
    [InlineData("marketIfTouched", false)]
    [InlineData("stopLimit", true)]
    [InlineData("limitIfTouched", true)]
    public void Conditional_order_respects_venue_flags(string kind, bool post)
    {
        using NodeHarness h = new();
        var node = h.Create("act.order", new { orderType = kind, tif = "day", postOnly = post });
        h.Eval(node, 1, new() { ["trigger"] = true, ["price"] = 101m });
        var order = Assert.Single(h.Orders);
        Assert.Equal(TimeInForce.Day, order.TimeInForce);
        Assert.Equal(post, order.IsPostOnly);
    }

    [Fact]
    public void Zero_latency_execution_is_filled_and_no_longer_working()
    {
        using NodeHarness h = new();
        var node = h.Create("act.order");
        h.OnSubmit = order => h.Execute(node, order, 1m, 100m);
        var v = h.Eval(node, 1, new() { ["trigger"] = true, ["quantity"] = 1m });
        Assert.Equal(true, v["filled"]);
        Assert.Equal(false, v["working"]);
    }

    [Fact]
    public void Average_price_uses_all_partial_executions_across_restart()
    {
        using NodeHarness h = new();
        var node = h.Create("act.order");
        h.Eval(node, 1, new() { ["trigger"] = true, ["quantity"] = 4m });
        Order order = Assert.Single(h.Orders);
        h.Execute(node, order, 1m, 100m);
        node = h.Restart(node, "act.order");
        h.Execute(node, order, 3m, 104m);
        Assert.Equal(103m, h.Eval(node, 2)["fillPrice"]);
    }

    [Fact]
    public void Mixed_keys_and_aliases_have_one_total_order()
    {
        string[] expected = ["02", "2", "10", "15a", "note"];
        for (int i = 0; i < expected.Length; i++)
        {
            NodeLevels levels = new();
            foreach (string key in expected.Skip(i).Concat(expected.Take(i)))
            {
                levels.Ensure(key);
            }

            Assert.Equal(expected, levels.All.Select(l => l.Key));
        }
    }

    [Fact]
    public void Loading_an_empty_order_drops_previous_identity_and_events()
    {
        TrackedOrder order = new()
        {
            Id = new ClientOrderId("prior"), PositionId = new PositionId("old"), FillPrice = 42m, PendingSubmitted = true,
            PendingFilled = true, PendingRejected = true, LastReason = "rejected",
        };
        order.Load(JsonSerializer.SerializeToElement(new { }));
        Assert.Null(order.Id);
        Assert.Null(order.PositionId);
        Assert.Null(order.FillPrice);
        Assert.Null(order.LastReason);
        Assert.False(order.PendingSubmitted || order.PendingFilled || order.PendingRejected);
    }

    [Fact]
    public void Grid_load_state_clears_stale_levels_and_guards_corrupt_json()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("act.grid", new { levels = 2, sizePerLevel = 0.01m });
        var armed = h.Eval(node, 1, new() { ["enable"] = true, ["from"] = 90m, ["to"] = 100m });
        Assert.Equal(true, armed["armed"]);
        Assert.Equal(2m, armed["levels"]);

        IStatefulNode stateful = Assert.IsAssignableFrom<IStatefulNode>(node);

        // Missing "levels" must clear previously armed levels rather than keeping stale ones.
        stateful.LoadState(JsonSerializer.SerializeToElement(new { }));
        var afterEmpty = h.Eval(node, 2, new() { ["enable"] = false });
        Assert.Equal(false, afterEmpty["armed"]);
        Assert.Equal(0m, afterEmpty["levels"]);

        // Re-arm and verify non-object JSON resets state cleanly without throwing.
        h.Eval(node, 3, new() { ["enable"] = true, ["from"] = 90m, ["to"] = 100m });
        using JsonDocument nullDoc = JsonDocument.Parse("null");
        stateful.LoadState(nullDoc.RootElement.Clone());
        var afterNull = h.Eval(node, 4, new() { ["enable"] = false });
        Assert.Equal(false, afterNull["armed"]);
        Assert.Equal(0m, afterNull["levels"]);

        // Fractional or overflowing roundTrips must fall back to 0 instead of throwing.
        using JsonDocument fracDoc = JsonDocument.Parse("""{ "armed": false, "roundTrips": 1.5 }""");
        stateful.LoadState(fracDoc.RootElement.Clone());
        Assert.Equal(0m, h.Eval(node, 5, new() { ["enable"] = false })["roundTrips"]);

        using JsonDocument bigDoc = JsonDocument.Parse("""{ "armed": false, "roundTrips": 5000000000 }""");
        stateful.LoadState(bigDoc.RootElement.Clone());
        Assert.Equal(0m, h.Eval(node, 6, new() { ["enable"] = false })["roundTrips"]);
    }
}
