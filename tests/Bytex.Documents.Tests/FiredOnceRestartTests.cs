using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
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

    [Theory]
    [InlineData(true, null)]
    [InlineData(true, 0)]
    [InlineData(false, 0)] // the entry was still resting at the save, then filled and closed
    public void A_position_closed_while_the_node_was_down_ends_the_run(bool hadPosition, int? closedAtSave)
    {
        using NodeHarness h = new();
        Position position = Closed(h);

        DocumentStrategy strategy = Restart(Once, Saved(hadPosition, closedAtSave), position);

        Assert.DoesNotContain(strategy.Decisions, d => d.Kind == "order");
        Assert.Equal("finished", strategy.StopReason);
        Assert.Contains(strategy.Decisions, d => d.Message == "stopped (finished)" && d.EventTime < UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 5, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void The_exit_left_by_a_position_closed_while_the_node_was_down_is_cancelled()
    {
        using NodeHarness h = new();
        Position position = Closed(h);
        Order exit = h.OrderFactory.Limit(h.Market.Id, OrderSide.Sell, h.Market.MakeQuantity(0.5m), h.Market.MakePrice(200_000m), reduceOnly: true);
        exit.Apply(new OrderSubmitted(exit.ModuleHostId, exit.StrategyId, exit.MarketKey, exit.ClientOrderId, position.AccountId, Guid.NewGuid(), default, default));
        exit.Apply(new OrderAccepted(exit.ModuleHostId, exit.StrategyId, exit.MarketKey, exit.ClientOrderId, new("V-exit"), position.AccountId, Guid.NewGuid(), default, default));

        Restart(Once, Saved(hadPosition: true, closedAtSave: 0), position, exit);

        // A cancel reached the venue, which refuses it only because it never held this seeded order.
        Assert.Contains(exit.Events, e => e is OrderCancelRejected);
    }

    [Fact]
    public void A_position_closed_before_the_state_was_saved_does_not_end_the_run()
    {
        using NodeHarness h = new();
        Position position = Closed(h);

        // Saved while the document still repeated, after one round trip.
        DocumentStrategy strategy = Restart(Once, Saved(hadPosition: true, closedAtSave: 1), position);

        Assert.Contains(strategy.Decisions, d => d.Kind == "order" && d.NodeId == "buy");
    }

    [Fact]
    public void A_position_opened_while_the_node_was_down_ends_the_run_when_it_closes()
    {
        using NodeHarness h = new();
        Position position = h.Open(0.5m, 100m);

        // The state was saved while the entry was still resting. The exit here is a plain sell, because the
        // simulated venue of this run never saw the entry and would refuse a reduce-only one.
        DocumentStrategy strategy = Restart(SellsOnTheCrossDown(Once), Saved(hadPosition: false, closedAtSave: 0), position);

        Assert.True(position.IsClosed);
        Assert.DoesNotContain(strategy.Decisions, d => d.Kind == "order" && d.NodeId == "buy");
        Assert.Equal("finished", strategy.StopReason);
    }

    private static Position Closed(NodeHarness h)
    {
        Position position = h.Open(0.5m, 100m);
        h.Change(position, -0.5m, 90m);
        return position;
    }

    private static DocumentStrategy Restart(StrategyDocument document, IDictionary<string, byte[]> state, Position position, Order? resting = null) =>
        Fixtures.RunWithSavedState(document, state, bars: 500, seed: cache =>
        {
            cache.AddPosition(position);
            if (resting is not null)
            {
                cache.AddOrder(resting, position.Id);
            }
        });

    private static StrategyDocument SellsOnTheCrossDown(StrategyDocument document) => document with
    {
        Nodes = [.. document.Nodes.Select(node => node.Id != "exit" ? node : node with
        {
            Type = "act.order",
            Params = JsonSerializer.SerializeToElement(new { side = "sell", orderType = "market", sizing = new { mode = "fixed", value = 0.5m }, onlyWhenFlat = false }),
        })],
    };

    private static Dictionary<string, byte[]> Saved(bool hadPosition, int? closedAtSave)
    {
        Dictionary<string, object> state = new() { ["index"] = 12, ["hadPosition"] = hadPosition, ["finished"] = false, ["nodes"] = new object() };
        if (closedAtSave is { } count)
        {
            state["closedPositions"] = count;
        }

        return new(StringComparer.Ordinal) { ["document"] = JsonSerializer.SerializeToUtf8Bytes(state) };
    }
}
