using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: NodeLevels fans order events out to every level's trackers, and only the cache tells a tracker that the venue
// has finished with an order it filled in full. The grid dispatched those events without one - OrderNode passes it -
// so a level's orders still read as working until the next bar's Refresh, and a SaveState taken in that window (a
// checkpoint, or the strategy stopping between the fill and the next evaluation) persisted working for orders the
// venue had already closed.
public sealed class GridLevelCacheTests
{
    [Fact]
    public void Filled_grid_level_orders_are_not_saved_as_still_working()
    {
        using NodeHarness h = new();
        h.OnSubmit = order =>
        {
            order.Apply(new OrderAccepted(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                new VenueOrderId("ack-" + order.ClientOrderId.Value), new AccountId("SIM-001"), Guid.NewGuid(), default, default));
            h.Store.UpdateOrder(order);
        };

        INodeEvaluator node = h.Create("act.grid", new { levels = 2, profitPerGrid = 0.5m, sizePerLevel = 0.01m, side = "buy", postOnly = false });
        h.Eval(node, 1, new Dictionary<string, object?> { ["enable"] = true, ["from"] = 90m, ["to"] = 100m });
        Assert.Equal(2, h.Orders.Count);

        // Level 1's entry fills at the venue.
        h.Execute(node, h.Orders[0], 0.01m, 90m);

        // The next bar's Work takes the profit: the level's exit order goes out, and fills too.
        h.Eval(node, 2, new Dictionary<string, object?> { ["enable"] = true, ["from"] = 90m, ["to"] = 100m });
        Assert.Equal(3, h.Orders.Count);
        Assert.Contains("grid:exit", h.Orders[2].Tags);
        h.Execute(node, h.Orders[2], 0.01m, 90.45m);

        // A save between a fill and the next evaluation - a checkpoint, or the strategy stopping - must not persist
        // working for an order the cache says the venue has closed. The entry's pendingFilled was consumed by the
        // next bar's Work, which is what placed the exit; the exit's fill is the one still in the window.
        JsonElement state = ((IStatefulNode)node).SaveState();
        JsonElement level = state.GetProperty("levels")[0];
        Assert.False(level.GetProperty("entry").GetProperty("working").GetBoolean());
        Assert.True(level.GetProperty("exit").GetProperty("pendingFilled").GetBoolean());
        Assert.False(level.GetProperty("exit").GetProperty("working").GetBoolean());
    }
}