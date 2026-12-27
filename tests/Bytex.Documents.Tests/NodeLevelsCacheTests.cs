using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Documents.Runtime;
using Xunit;

namespace Bytex.Documents.Tests;

// Why: TrackedOrder.OnOrderEvent takes the cache because only the cache says the venue has finished with an order it
// filled in full. NodeLevels hands events to every level's trackers, so it forwards the cache; a level whose orders
// still read as working after their fills is a level a node cannot tell apart from one still resting at the venue.
public sealed class NodeLevelsCacheTests
{
    [Fact]
    public void NodeLevels_forwards_the_cache_to_both_sides_of_a_level()
    {
        using NodeHarness h = new();
        Order entry = h.OrderFactory.Market(h.Market.Id, OrderSide.Buy, h.Market.MakeQuantity(0.01m));
        Order exit = h.OrderFactory.Limit(h.Market.Id, OrderSide.Sell, h.Market.MakeQuantity(0.01m), h.Market.MakePrice(50_100m));
        h.Store.AddOrder(entry);
        h.Store.AddOrder(exit);

        NodeLevels levels = new();
        NodeLevel level = levels.Ensure("1");
        level.Entry.Track(entry, index: 1);
        level.Exit.Track(exit, index: 2);

        OrderFilled entryFill = h.Fill(0.01m, 50_000m, new PositionId("P-1"), order: entry);
        entry.Apply(entryFill);
        h.Store.UpdateOrder(entry);
        OrderFilled exitFill = h.Fill(-0.01m, 50_100m, new PositionId("P-1"), order: exit);
        exit.Apply(exitFill);
        h.Store.UpdateOrder(exit);
        Assert.True(entry.IsClosed);
        Assert.True(exit.IsClosed);

        levels.OnOrderEvent(entryFill, h.Store);
        levels.OnOrderEvent(exitFill, h.Store);

        Assert.True(level.Entry.PendingFilled);
        Assert.False(level.Entry.IsWorking);
        Assert.True(level.Exit.PendingFilled);
        Assert.False(level.Exit.IsWorking);
    }
}