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

    // Pieces fill while the strategy is down: the cache is reconciled before state is restored, so no event
    // for them ever reaches the node.
    [Theory]
    [InlineData(1, 1, 0)]
    [InlineData(0, 2, 0)]
    [InlineData(0, 1, 1)]
    public void Worked_order_counts_pieces_filled_while_the_strategy_was_down(int heard, int missed, int after)
    {
        using NodeHarness h = new();
        object settings = new { work = new { algorithm = "twap", horizonMinutes = "5", intervalMinutes = "1" } };
        var node = h.Create("act.order", settings);
        h.Eval(node, 1, new() { ["trigger"] = true, ["quantity"] = 2m });
        Order parent = Assert.Single(h.Orders);

        int pieces = 0;
        Order Piece()
        {
            Order piece = MarketOrder.Create(new OrderParams
            {
                ModuleHostId = parent.ModuleHostId, StrategyId = parent.StrategyId, MarketKey = parent.MarketKey,
                ClientOrderId = new ClientOrderId($"{parent.ClientOrderId.Value}-E{++pieces}"), Side = parent.Side,
                Quantity = h.Market.MakeQuantity(1m), TimeInForce = TimeInForce.Gtc, OrderScheduleId = parent.OrderScheduleId,
                ExecSpawnId = parent.ClientOrderId, InitId = Guid.NewGuid(), CreatedTime = h.Clock.Timestamp,
            });
            h.Store.AddOrder(piece);
            return piece;
        }

        decimal Price() => pieces == 1 ? 100m : 104m;

        for (int i = 0; i < heard; i++)
        {
            h.Execute(node, Piece(), 1m, Price());
        }

        node = h.Restart(node, "act.order", settings);
        for (int i = 0; i < missed; i++)
        {
            Order piece = Piece();
            piece.Apply(h.Fill(1m, Price(), new PositionId("filled"), order: piece));
            h.Store.UpdateOrder(piece);
        }

        for (int i = 0; i < after; i++)
        {
            h.Execute(node, Piece(), 1m, Price());
        }

        var values = h.Eval(node, 2);
        Assert.Equal(true, values["filled"]);
        Assert.Equal(false, values["working"]);
        Assert.Equal(102m, values["fillPrice"]);
        Assert.Equal(false, h.Eval(node, 3)["filled"]);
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
}
