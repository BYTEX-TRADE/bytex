using System.Text.Json;
using Bytex.Backtest;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

public sealed class ReduceOnlyOrderNodeTests
{
    // A reduce-only order exists to act on an open position, so "only when flat" (on by default) cannot apply to it.
    [Fact]
    public void A_reduce_only_order_used_as_the_exit_closes_the_position()
    {
        StrategyDocument document = Fixtures.Example("ema-cross");
        document = document with
        {
            Nodes = [.. document.Nodes.Select(node => node.Id != "exit" ? node : node with
            {
                Type = "act.order",
                Params = JsonSerializer.SerializeToElement(new { side = "sell", reduceOnly = true, sizing = new { mode = "fixed", value = 0.5m } }),
            })],
        };

        (BacktestResult result, DocumentStrategy strategy) = Fixtures.RunBacktest(document);

        Assert.Contains(strategy.Decisions, d => d.Kind == "order" && d.NodeId == "exit");
        Assert.True(result.Positions.Count(p => p.TsClosed is not null) > 0, "the exit never closed a position");
    }
}
