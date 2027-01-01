using Bytex.Core.Model.Positions;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

// A position the venue closes while the node is stopped is applied to the cache before the strategy runs again, so no
// position event ever reaches the guard.
public sealed class CooldownRestartTests
{
    [Theory]
    [InlineData(90, false, false)]
    [InlineData(110, false, true)]
    [InlineData(110, true, false)]
    public void A_position_that_closed_while_the_node_was_down_is_still_cooled_down_from(int exit, bool afterAnyClose, bool ok)
    {
        using NodeHarness h = new();
        var settings = new { bars = 3, afterAnyClose };
        INodeEvaluator node = h.Create("risk.cooldown", settings);
        Position position = h.Open(1m, 100m, node);
        h.Eval(node, 1);
        INodeEvaluator restarted = h.Restart(node, "risk.cooldown", settings);
        h.Change(position, -1m, exit); // nothing is listening: this is the close the node never hears

        var first = h.Eval(restarted, 2);

        Assert.Equal(ok, first["ok"]);
        Assert.Equal(ok ? 0m : 3m, first["barsLeft"]);
        Assert.Equal(true, h.Eval(restarted, 5)["ok"]);
    }

    [Fact]
    public void A_position_the_node_never_heard_open_is_watched_too()
    {
        using NodeHarness h = new();
        var settings = new { bars = 3 };
        INodeEvaluator node = h.Create("risk.cooldown", settings);
        Position position = h.Open(1m, 100m); // adopted at a restart, say
        h.Eval(node, 1);
        INodeEvaluator restarted = h.Restart(node, "risk.cooldown", settings);
        h.Change(position, -1m, 90m);

        Assert.Equal(false, h.Eval(restarted, 2)["ok"]);
    }

    [Fact]
    public void A_close_the_node_heard_is_not_counted_again_after_a_restart()
    {
        using NodeHarness h = new();
        var settings = new { bars = 3 };
        INodeEvaluator node = h.Create("risk.cooldown", settings);
        Position position = h.Open(1m, 100m, node);
        h.Change(position, -1m, 90m, node);
        h.Eval(node, 1);
        h.Eval(node, 4);

        INodeEvaluator restarted = h.Restart(node, "risk.cooldown", settings);

        Assert.Equal(true, h.Eval(restarted, 5)["ok"]);
    }
}
