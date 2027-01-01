using System.Text.Json;
using Bytex.Core.Model.Positions;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

/// <summary>
/// A stop can fill while the node is down. Reconciliation books it before the strategy runs, so the restored
/// risk.dailyLoss has to find that loss in the cache.
/// </summary>
public sealed class DailyLossOfflineTests
{
    private static readonly object Settings = new { limit = 5m };

    [Fact]
    public void A_loss_taken_while_the_node_was_down_counts_against_the_day()
    {
        using NodeHarness h = new();
        Position position = h.Open(1m, 100m);
        INodeEvaluator node = h.Create("risk.dailyLoss", Settings);
        h.Eval(node, 1);
        JsonElement saved = ((IStatefulNode)node).SaveState();

        h.Change(position, -1m, 90m);
        IReadOnlyDictionary<string, object?> outputs = h.Eval(Restore(h, saved), 2);

        Assert.Equal(-10m, outputs["todayPnl"]);
        Assert.False((bool)outputs["ok"]!);
    }

    [Fact]
    public void A_loss_taken_before_the_save_is_counted_once()
    {
        using NodeHarness h = new();
        Position position = h.Open(2m, 100m);
        INodeEvaluator node = h.Create("risk.dailyLoss", Settings);
        h.Eval(node, 1);
        h.Change(position, -1m, 97m, node);
        JsonElement saved = ((IStatefulNode)node).SaveState();

        h.Change(position, -1m, 96m);
        IReadOnlyDictionary<string, object?> outputs = h.Eval(Restore(h, saved), 2);

        Assert.Equal(-7m, outputs["todayPnl"]);
    }

    [Fact]
    public void A_loss_taken_while_down_on_a_later_day_counts_against_that_day()
    {
        using NodeHarness h = new();
        Position position = h.Open(1m, 100m);
        INodeEvaluator node = h.Create("risk.dailyLoss", Settings);
        h.Eval(node, 1);
        JsonElement saved = ((IStatefulNode)node).SaveState();

        const int tomorrow = 24 * 60;
        h.Change(position, -1m, 90m, minute: tomorrow + 1);
        IReadOnlyDictionary<string, object?> outputs = h.Eval(Restore(h, saved), tomorrow + 2);

        Assert.Equal(-10m, outputs["todayPnl"]);
    }

    // Without a persisted cache the venue's report rebuilds the position under the same id with nothing realized.
    [Fact]
    public void A_position_rebuilt_under_the_same_id_does_not_forgive_the_saved_loss()
    {
        JsonElement saved;
        using (NodeHarness h = new())
        {
            Position position = h.Open(2m, 100m);
            INodeEvaluator node = h.Create("risk.dailyLoss", Settings);
            h.Eval(node, 1);
            h.Change(position, -1m, 94m, node);
            saved = ((IStatefulNode)node).SaveState();
        }

        using NodeHarness restarted = new();
        restarted.Open(1m, 94m, minute: 3);

        Assert.Equal(-6m, restarted.Eval(Restore(restarted, saved), 4)["todayPnl"]);
    }

    [Fact]
    public void Saving_again_before_the_first_evaluation_keeps_the_loss_found_for_a_later_day()
    {
        using NodeHarness h = new();
        Position position = h.Open(1m, 100m);
        INodeEvaluator node = h.Create("risk.dailyLoss", Settings);
        h.Eval(node, 1);
        JsonElement saved = ((IStatefulNode)node).SaveState();

        const int tomorrow = 24 * 60;
        h.Change(position, -1m, 90m, minute: tomorrow + 1);
        JsonElement again = ((IStatefulNode)Restore(h, saved)).SaveState();

        Assert.Equal(-10m, h.Eval(Restore(h, again), tomorrow + 2)["todayPnl"]);
    }

    private static INodeEvaluator Restore(NodeHarness h, JsonElement state)
    {
        INodeEvaluator fresh = h.Create("risk.dailyLoss", Settings);
        ((IStatefulNode)fresh).LoadState(state);
        return fresh;
    }
}
