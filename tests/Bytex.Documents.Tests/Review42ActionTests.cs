using Bytex.Core.Model;
using Bytex.Core.Model.Orders;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

public sealed class Review42ActionTests
{
    [Theory]
    [InlineData("act.order")]
    [InlineData("act.bracket")]
    public void Issue5840_Filled_signals_completion_once_even_when_a_fill_is_redelivered(string type)
    {
        using NodeHarness h = new();
        var action = h.Create(type);
        var next = h.Create("act.order");
        h.Eval(action, 0, new() { ["trigger"] = true, ["quantity"] = 2m, ["entry"] = 100m, ["stop"] = 90m, ["target"] = 110m });
        Order entry = h.Orders[0];
        int before = h.Orders.Count;

        void Observe(int bar, bool complete)
        {
            var result = h.Eval(action, bar);
            Assert.Equal(complete, result["filled"]);
            h.Eval(next, bar, new() { ["trigger"] = result["filled"] });
        }

        h.Execute(action, entry, 1m, 100m);
        Assert.Equal(OrderStatus.PartiallyFilled, entry.Status);
        Observe(1, false);
        Assert.Equal(before, h.Orders.Count);
        h.Execute(action, entry, 1m, 102m);
        Assert.Equal(OrderStatus.Filled, entry.Status);
        Observe(2, true);
        Observe(3, false);
        ((IOrderEventObserver)action).OnOrderEvent(entry.LastEvent);
        Observe(4, false);
        Assert.Equal(before + 1, h.Orders.Count);
    }
}

public partial class DocumentFrameTests
{
    [Theory]
    [InlineData(true, 4)]
    [InlineData(false, 1)]
    public void Issue3000_Gate_preserves_every_enabled_timer_tick_and_sustained_level_edges(bool pulse, int expected)
    {
        var graph = Document(
            [Node("clock", "flow.timer", new { everyBars = 1, fireImmediately = true }),
             Node("start", "flow.counter", new { target = 3 }),
             Node("gate", "flow.gate")],
            [Wire("clock:tick", "start:increment"),
             Wire(pulse ? "clock:tick" : "start:reached", "gate:in"),
             Wire("start:reached", "gate:enable"),
             Wire("gate:out", "buy:trigger")]);
        var (result, strategy) = Fixtures.RunBacktest(graph, 6);
        Assert.Equal(6m, strategy.LastValues["start:count"]);
        Assert.Equal(expected, result.Fills.Count);
    }
}
