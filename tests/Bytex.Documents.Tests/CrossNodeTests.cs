using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

// #3262: cond.cross documents "from at or below the reference to above it", but the node
// only remembers a previous side when the sample was strictly above or below, so an equal
// first sample is forgotten and the move that follows it never counts as a crossing.
public class CrossNodeTests
{
    [Fact]
    public void An_equal_first_sample_still_lets_the_next_sample_cross_above()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("cond.cross", new { direction = "above" });

        Assert.Equal(false, h.Eval(node, 1, new() { ["value"] = 100m, ["reference"] = 100m })["out"]);
        Assert.Equal(true, h.Eval(node, 2, new() { ["value"] = 101m, ["reference"] = 100m })["out"]);
    }

    [Fact]
    public void An_equal_first_sample_still_lets_the_next_sample_cross_below()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("cond.cross", new { direction = "below" });

        Assert.Equal(false, h.Eval(node, 1, new() { ["value"] = 100m, ["reference"] = 100m })["out"]);
        Assert.Equal(true, h.Eval(node, 2, new() { ["value"] = 99m, ["reference"] = 100m })["out"]);
    }
}
