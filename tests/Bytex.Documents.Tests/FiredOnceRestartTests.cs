using Bytex.Core.Model.Positions;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;

namespace Bytex.Documents.Tests;

/// <summary>
/// A fired-once document finishes when its first position closes. A position that opens or closes while the node is
/// down raises no event for the strategy, so the restored run has to read the outcome from the cache.
/// </summary>
public sealed class FiredOnceRestartTests
{
    private static StrategyDocument Once => Fixtures.Example("ema-cross") with { Repeat = new RepeatSettings { Enabled = false } };

    [Fact]
    public void A_position_closed_while_the_node_was_down_ends_the_run()
    {
        using NodeHarness h = new();
        Position position = h.Open(0.5m, 100m);
        h.Change(position, -0.5m, 90m);

        DocumentStrategy strategy = Fixtures.RunWithSavedState(Once, Saved(hadPosition: true), bars: 500, cached: position);

        Assert.DoesNotContain(strategy.Decisions, d => d.Kind == "order");
        Assert.Equal("finished", strategy.StopReason);
    }

    [Fact]
    public void A_position_opened_while_the_node_was_down_ends_the_run_when_it_closes()
    {
        using NodeHarness h = new();
        Position position = h.Open(0.5m, 100m);

        // The state was saved while the entry was still resting. The exit here is a plain sell, because the
        // simulated venue of this run never saw the entry and would refuse a reduce-only one.
        DocumentStrategy strategy = Fixtures.RunWithSavedState(SellsOnTheCrossDown(Once), Saved(hadPosition: false), bars: 500, cached: position);

        Assert.True(position.IsClosed);
        Assert.DoesNotContain(strategy.Decisions, d => d.Kind == "order" && d.NodeId == "buy");
        Assert.Equal("finished", strategy.StopReason);
    }

    private static StrategyDocument SellsOnTheCrossDown(StrategyDocument document) => document with
    {
        Nodes = [.. document.Nodes.Select(node => node.Id != "exit" ? node : node with
        {
            Type = "act.order",
            Params = System.Text.Json.JsonSerializer.SerializeToElement(new { side = "sell", orderType = "market", sizing = new { mode = "fixed", value = 0.5m }, onlyWhenFlat = false }),
        })],
    };

    private static Dictionary<string, byte[]> Saved(bool hadPosition) => new(StringComparer.Ordinal)
    {
        ["document"] = System.Text.Encoding.UTF8.GetBytes(
            "{\"index\":12,\"hadPosition\":" + (hadPosition ? "true" : "false") + ",\"finished\":false,\"nodes\":{}}"),
    };
}
