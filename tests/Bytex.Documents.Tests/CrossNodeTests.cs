using System.Text.Json;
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

    // Equality counts as "at or below" for above (and "at or above" for below), so touching
    // the reference and returning to the same side is a crossing by the documented wording.
    [Fact]
    public void An_equal_sample_between_two_above_samples_still_crosses()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("cond.cross", new { direction = "above" });

        Assert.Equal(false, h.Eval(node, 1, new() { ["value"] = 101m, ["reference"] = 100m })["out"]);
        Assert.Equal(false, h.Eval(node, 2, new() { ["value"] = 100m, ["reference"] = 100m })["out"]);
        Assert.Equal(true, h.Eval(node, 3, new() { ["value"] = 101m, ["reference"] = 100m })["out"]);
    }

    [Fact]
    public void An_equal_sample_between_two_below_samples_still_crosses()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("cond.cross", new { direction = "below" });

        Assert.Equal(false, h.Eval(node, 1, new() { ["value"] = 99m, ["reference"] = 100m })["out"]);
        Assert.Equal(false, h.Eval(node, 2, new() { ["value"] = 100m, ["reference"] = 100m })["out"]);
        Assert.Equal(true, h.Eval(node, 3, new() { ["value"] = 99m, ["reference"] = 100m })["out"]);
    }

    [Fact]
    public void Cross_restarts_from_a_saved_equal_sample()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("cond.cross", new { direction = "above" });
        Assert.Equal(false, h.Eval(node, 1, new() { ["value"] = 100m, ["reference"] = 100m })["out"]);

        // An equal sample can now be persisted: sign = 0 together with seen = true.
        JsonElement state = Assert.IsAssignableFrom<IStatefulNode>(node).SaveState();
        Assert.Equal(0, state.GetProperty("sign").GetInt32());
        Assert.True(state.GetProperty("seen").GetBoolean());

        node = h.Restart(node, "cond.cross", new { direction = "above" });
        Assert.Equal(true, h.Eval(node, 2, new() { ["value"] = 101m, ["reference"] = 100m })["out"]);
    }
}
