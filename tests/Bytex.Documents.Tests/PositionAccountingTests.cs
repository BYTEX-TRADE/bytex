using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

public class PositionAccountingTests
{
    [Theory]
    [InlineData(9, 1)]
    [InlineData(3, 2)]
    public void Add_count_compares_with_immediately_previous_size(int next, int adds)
    {
        using NodeHarness h = new();
        var node = h.Create("data.position");
        var p = h.Open(10m, 100m, observer: node);
        h.Eval(node, 1);
        if (next == 3)
        {
            h.Change(p, -8m, 101m, node);
            h.Change(p, 1m, 102m, node);
        }
        else
        {
            h.Change(p, -1m, 101m, node);
        }

        Assert.Equal(next, p.Quantity.Value);
        Assert.Equal((decimal)adds, h.Eval(node, 2)["adds"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_pending_exit_does_not_erase_scale_ins_on_the_next_position(bool restart)
    {
        using NodeHarness h = new();
        var node = h.Create("data.position");
        var first = h.Open(1m, 100m, node);
        h.Eval(node, 1);

        h.Change(first, -1m, 105m, node, minute: 2);
        var next = h.Open(1m, 102m, node, minute: 2);
        h.Change(next, 1m, 104m, node, minute: 2);
        if (restart)
        {
            node = h.Restart(node, "data.position");
        }

        var values = h.Eval(node, 2);
        Assert.Equal(h.Market.MakePrice(105m), values["lastExitPrice"]);
        Assert.Equal(0m, values["barsHeld"]);
        Assert.Equal(2m, values["adds"]);
        Assert.Equal(2m, h.Eval(node, 3)["adds"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Restored_position_reports_its_add_and_close(bool legacy)
    {
        using NodeHarness h = new();
        var node = h.Create("data.position");
        var p = h.Open(2m, 100m, observer: node);
        h.Eval(node, 1);
        if (legacy)
        {
            node = h.Create("data.position");
            ((IStatefulNode)node).LoadState(JsonSerializer.SerializeToElement(new { openedAt = 1, adds = 1 }));
            h.Eval(node, 2);
        }
        else
        {
            node = h.Restart(node, "data.position");
        }

        h.Change(p, 1m, 101m, node);
        Assert.Equal(2m, h.Eval(node, 3)["adds"]);
        h.Change(p, -3m, 99m, node);
        Assert.Equal(h.Market.MakePrice(99m), h.Eval(node, 4)["lastExitPrice"]);
    }

    [Fact]
    public void Tick_returns_use_the_trade_mark()
    {
        using NodeHarness h = new();
        var node = h.Create("data.position");
        h.Open(1m, 100m, observer: node);
        TradeTick tick = new(h.Market.Id, h.Market.MakePrice(110m), h.Market.MakeQuantity(1), AggressorSide.Buyer, new TradeId("trade"), default, default);
        var values = h.Eval(node, 1, new() { ["stop"] = 95m }, trade: tick);
        Assert.Equal(10m, values["unrealizedPct"]);
        Assert.Equal(2m, values["unrealizedR"]);
    }

    [Fact]
    public void Cached_instrument_prices_do_not_substitute_the_bar_close()
    {
        using NodeHarness h = new();
        var node = h.Create("data.position", cachedOnly: true);
        var p = h.Open(1m, 110m, observer: node);
        Assert.Equal(h.Market.MakePrice(110m), h.Eval(node, 1)["avgEntry"]);
        h.Change(p, -1m, 98m, node);
        Assert.Equal(h.Market.MakePrice(98m), h.Eval(node, 2)["lastExitPrice"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Loss_before_the_first_frame_of_a_day_counts(bool previous)
    {
        using NodeHarness h = new();
        var node = h.Create("risk.dailyLoss", new { limit = 5m });
        var p = h.Open(1m, 100m);
        if (previous)
        {
            h.Eval(node, 1439);
        }

        h.Change(p, -1m, 90m, node, minute: 1440);
        var values = h.Eval(node, 1441);
        Assert.Equal(-10m, values["todayPnl"]);
        Assert.Equal(false, values["ok"]);
        Assert.Equal(0m, h.Eval(node, 2880)["todayPnl"]);
    }

    [Theory]
    [InlineData("act.order")]
    [InlineData("act.bracket")]
    public void Another_strategy_does_not_block_flat_entry(string type)
    {
        using NodeHarness h = new();
        h.Open(2m, 101m, owner: new StrategyId("Other-002"));
        var node = h.Create(type);
        var v = h.Eval(node, 0, new() { ["trigger"] = true, ["stop"] = 90m, ["target"] = 110m });
        Assert.Equal(true, v["submitted"]);
    }

    [Fact]
    public void Closing_a_long_ignores_a_different_strategys_short()
    {
        using NodeHarness h = new();
        h.Open(2m, 100m);
        h.Open(-2m, 101m, owner: new StrategyId("Other-002"));
        h.Eval(h.Create("act.close"), 1, new() { ["trigger"] = true });
        Order order = Assert.Single(h.Orders);
        Assert.Equal(OrderSide.Sell, order.Side);
        Assert.Equal(2m, order.Quantity.Value);
    }
}
