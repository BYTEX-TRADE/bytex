using Bytex.Core.Model.Data;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

// Why: a condition wired to this node trades on what it publishes. A window in which nothing traded has no money flow, so
// the node has to publish no value for it rather than a zero, which a condition would read as buying and selling in balance.
public sealed class ChaikinMoneyFlowNodeTests
{
    [Fact]
    public void It_publishes_the_indicator_once_the_window_is_full()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("ind.cmf", new { period = 2 }, ["bars"]);

        IReadOnlyDictionary<string, object?> first = Feed(h, node, 1, open: 100m, close: 104m, volume: 3m);
        Assert.Equal(false, first["ready"]);
        Assert.Null(first.GetValueOrDefault("value"));

        // All of 3 bought, all of 1 sold: (3 - 1) / 4.
        IReadOnlyDictionary<string, object?> second = Feed(h, node, 2, open: 104m, close: 100m, volume: 1m);
        Assert.Equal(true, second["ready"]);
        Assert.Equal(0.5m, second["value"]);
    }

    [Fact]
    public void It_publishes_no_value_while_nothing_trades_and_resumes_with_the_next_volume()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("ind.cmf", new { period = 1 }, ["bars"]);
        Assert.Equal(1m, Feed(h, node, 1, open: 100m, close: 104m, volume: 3m)["value"]);

        IReadOnlyDictionary<string, object?> halted = Feed(h, node, 2, open: 104m, close: 104m, volume: 0m);
        Assert.Equal(false, halted["ready"]);
        Assert.Null(halted.GetValueOrDefault("value"));

        Assert.Equal(-1m, Feed(h, node, 3, open: 104m, close: 100m, volume: 2m)["value"]);
    }

    private static IReadOnlyDictionary<string, object?> Feed(NodeHarness h, INodeEvaluator node, int minute, decimal open, decimal close, decimal volume)
    {
        // The runtime updates a node's indicators with the closed bar before it evaluates the node.
        Bar bar = h.Candle(minute, close, volume, open);
        Assert.Single(Assert.IsAssignableFrom<IIndicatorHost>(node).Indicators).Indicator.Update(bar);
        return h.Eval(node, minute, bar: bar);
    }
}
