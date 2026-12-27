using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Timing;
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
    public void Bracket_restart_adopts_reconciled_pre_restart_position_id_and_emits_closed_pulse()
    {
        JsonElement saved;
        using (NodeHarness before = new())
        {
            ((TestClock)before.Clock).SetTime(UnixNanos.FromSeconds(60));
            INodeEvaluator node = before.Create("act.bracket");
            before.OnSubmit = order =>
            {
                if (order.ParentOrderId is null)
                {
                    before.Execute(node, order, 1m, 100m);
                }
            };

            IReadOnlyDictionary<string, object?> entered = before.Eval(node, 1,
                new() { ["trigger"] = true, ["stop"] = 90m, ["target"] = 110m, ["quantity"] = 1m },
                before.Candle(1, 100m));
            Assert.Equal(true, entered["filled"]);
            Assert.Equal(new PositionId("filled"), entered["position"]);
            using CommaDecimalCulture culture = new();
            saved = ((IStatefulNode)node).SaveState();
        }

        using NodeHarness after = new();
        ((TestClock)after.Clock).SetTime(UnixNanos.FromSeconds(300));
        Position reconciled = new(after.Market, after.Fill(1m, 100m, new PositionId("RECONCILED-1"), minute: 1));
        after.Store.AddPosition(reconciled);

        INodeEvaluator resumed = after.Create("act.bracket");
        using (new CommaDecimalCulture())
        {
            ((IStatefulNode)resumed).LoadState(saved);
        }

        IReadOnlyDictionary<string, object?> first = after.Eval(resumed, 5,
            new() { ["trigger"] = false, ["stop"] = 90m, ["target"] = 110m },
            after.Candle(5, 102m));
        Assert.Equal(new PositionId("RECONCILED-1"), first["position"]);
        Assert.Equal(false, first["closed"]);

        // Closing the reconciled position must fire act.bracket's closed pulse.
        after.Change(reconciled, -1m, 110m, observer: resumed, minute: 6);
        IReadOnlyDictionary<string, object?> closed = after.Eval(resumed, 6,
            new() { ["trigger"] = false, ["stop"] = 90m, ["target"] = 110m },
            after.Candle(6, 110m));
        Assert.Equal(true, closed["closed"]);
    }

    [Fact]
    public void Bracket_restart_emits_closed_pulse_and_does_not_adopt_position_opened_after_restart()
    {
        JsonElement saved;
        using (NodeHarness before = new())
        {
            ((TestClock)before.Clock).SetTime(UnixNanos.FromSeconds(60));
            INodeEvaluator node = before.Create("act.bracket");
            before.OnSubmit = order =>
            {
                if (order.ParentOrderId is null)
                {
                    before.Execute(node, order, 1m, 100m);
                }
            };

            before.Eval(node, 1, new() { ["trigger"] = true, ["stop"] = 90m, ["target"] = 110m, ["quantity"] = 1m }, before.Candle(1, 100m));
            saved = ((IStatefulNode)node).SaveState();
        }

        using NodeHarness after = new();
        ((TestClock)after.Clock).SetTime(UnixNanos.FromSeconds(300));
        INodeEvaluator resumed = after.Create("act.bracket");
        ((IStatefulNode)resumed).LoadState(saved);

        // Pre-restart position closed offline; a brand-new position opened after the restart timestamp.
        Position postRestart = new(after.Market, after.Fill(1m, 101m, new PositionId("POST-RESTART-1"), minute: 6));
        after.Store.AddPosition(postRestart);

        IReadOnlyDictionary<string, object?> frame = after.Eval(resumed, 6,
            new() { ["trigger"] = false, ["stop"] = 90m, ["target"] = 110m },
            after.Candle(6, 101m));
        Assert.Equal(true, frame["closed"]);
        Assert.False(frame.ContainsKey("position"));
    }

    [Fact]
    public void Bracket_restart_handles_reconciled_position_close_arriving_before_first_bar()
    {
        JsonElement saved;
        using (NodeHarness before = new())
        {
            ((TestClock)before.Clock).SetTime(UnixNanos.FromSeconds(60));
            INodeEvaluator node = before.Create("act.bracket");
            before.OnSubmit = order =>
            {
                if (order.ParentOrderId is null)
                {
                    before.Execute(node, order, 1m, 100m);
                }
            };

            before.Eval(node, 1, new() { ["trigger"] = true, ["stop"] = 90m, ["target"] = 110m, ["quantity"] = 1m }, before.Candle(1, 100m));
            saved = ((IStatefulNode)node).SaveState();
        }

        using NodeHarness after = new();
        ((TestClock)after.Clock).SetTime(UnixNanos.FromSeconds(300));
        Position reconciled = new(after.Market, after.Fill(1m, 100m, new PositionId("RECONCILED-EARLY"), minute: 1));
        after.Store.AddPosition(reconciled);

        INodeEvaluator resumed = after.Create("act.bracket");
        ((IStatefulNode)resumed).LoadState(saved);

        // Position closes on a venue fill before Evaluate has run its first post-restart bar.
        after.Change(reconciled, -1m, 90m, observer: resumed, minute: 5);
        IReadOnlyDictionary<string, object?> frame = after.Eval(resumed, 5,
            new() { ["trigger"] = false, ["stop"] = 90m, ["target"] = 110m },
            after.Candle(5, 90m));
        Assert.Equal(true, frame["closed"]);
        Assert.False(frame.ContainsKey("position"));
    }

    [Fact]
    public void Bracket_restart_while_flat_after_normal_close_does_not_emit_duplicate_closed_pulse()
    {
        JsonElement saved;
        using (NodeHarness before = new())
        {
            ((TestClock)before.Clock).SetTime(UnixNanos.FromSeconds(60));
            INodeEvaluator node = before.Create("act.bracket");
            Position? opened = null;
            before.OnSubmit = order =>
            {
                if (order.ParentOrderId is null)
                {
                    opened = new Position(before.Market, before.Fill(1m, 100m, new PositionId("filled"), minute: 1, order: order));
                    before.Store.AddPosition(opened);
                    before.Execute(node, order, 1m, 100m);
                }
            };

            before.Eval(node, 1, new() { ["trigger"] = true, ["stop"] = 90m, ["target"] = 110m, ["quantity"] = 1m }, before.Candle(1, 100m));
            before.Change(opened!, -1m, 110m, observer: node, minute: 2);
            IReadOnlyDictionary<string, object?> closedFrame = before.Eval(node, 2,
                new() { ["trigger"] = false, ["stop"] = 90m, ["target"] = 110m },
                before.Candle(2, 110m));
            Assert.Equal(true, closedFrame["closed"]);
            Assert.False(closedFrame.ContainsKey("position"));
            saved = ((IStatefulNode)node).SaveState();
        }

        using NodeHarness after = new();
        ((TestClock)after.Clock).SetTime(UnixNanos.FromSeconds(300));
        INodeEvaluator resumed = after.Create("act.bracket");
        ((IStatefulNode)resumed).LoadState(saved);

        IReadOnlyDictionary<string, object?> afterRestart = after.Eval(resumed, 5,
            new() { ["trigger"] = false, ["stop"] = 90m, ["target"] = 110m },
            after.Candle(5, 110m));
        Assert.Equal(false, afterRestart["closed"]);
        Assert.False(afterRestart.ContainsKey("position"));
    }
}
