using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

public sealed class ExitBoundaryTests
{
    private static void Accept(NodeHarness h, Order order)
    {
        order.Apply(new OrderAccepted(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
            new VenueOrderId("ack-" + order.ClientOrderId.Value), new AccountId("SIM-001"), Guid.NewGuid(), default, default));
        h.Store.UpdateOrder(order);
    }

    private static NodeHarness Started()
    {
        NodeHarness h = new();
        h.OnSubmit = order => Accept(h, order);
        return h;
    }

    private static void MarkSubmitted(NodeHarness h, Order order, AccountId? accountId)
    {
        order.Apply(new OrderSubmitted(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, accountId, Guid.NewGuid(), default, default));
        h.Store.UpdateOrder(order);
    }

    [Fact]
    public void Restart_preserves_the_original_time_stop_deadline()
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var settings = new { timeStopBars = 3 };
        var exit = h.Create("risk.exit", settings);
        h.Eval(exit, 1, new() { ["position"] = position.Id });
        exit = h.Restart(exit, "risk.exit", settings);
        h.Eval(exit, 3);
        Assert.Equal(0, h.CloseRequests);
        h.Eval(exit, 4);
        Assert.Equal(1, h.CloseRequests);
        Assert.Equal(2, h.Orders.Count);
    }

    [Fact]
    public void One_time_stop_while_the_close_is_in_flight()
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var exit = h.Create("risk.exit", new { timeStopBars = 2 });
        h.Eval(exit, 1, new() { ["position"] = position.Id });
        h.Eval(exit, 3);
        h.Eval(exit, 3);
        h.Eval(exit, 4);
        Assert.Equal(1, h.CloseRequests);
        Assert.Empty(h.Canceled);
    }

    [Fact]
    public void A_synchronous_time_stop_releases_both_exits_and_pulses_once()
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var exit = h.Create("risk.exit", new { timeStopBars = 2 });
        h.Eval(exit, 1, new() { ["position"] = position.Id });
        h.OnClose = () => h.Change(position, -1m, 100m, exit);
        var result = h.Eval(exit, 3);
        Assert.Equal(true, result["closed"]);
        Assert.Equal(false, result["managing"]);
        Assert.False(result.ContainsKey("stop") || result.ContainsKey("target"));
        Assert.Equal(h.Orders, h.Canceled);
        Assert.Equal(false, h.Eval(exit, 4)["closed"]);
        Assert.Equal(2, h.Canceled.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Average_entry_updates_quantity_and_price_in_one_request(bool onFill)
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var exit = h.Create("risk.exit", new { anchor = "averageEntry", stop = new { anchor = "percent", offset = new { value = 5m } } });
        h.Eval(exit, 1, new() { ["position"] = position.Id });
        h.Change(position, 1m, 120m, onFill ? exit : null);
        if (!onFill)
        {
            h.Eval(exit, 2);
        }

        Assert.Equal(2, h.Modified.Count);
        Assert.All(h.Modified, item => Assert.Equal(2m, item.Quantity?.Value));
        Assert.Equal(104.5m, h.Modified[0].Trigger?.Value);
        Assert.Equal(121m, h.Modified[1].Price?.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_rejected_resize_replaces_only_the_remaining_position(bool stop)
    {
        using NodeHarness h = Started();
        var position = h.Open(3m, 100m);
        var exit = h.Create("risk.exit");
        h.Eval(exit, 1, new() { ["position"] = position.Id });
        Order order = h.Orders[stop ? 0 : 1];
        h.Execute(exit, order, 1m, 100m);
        h.Change(position, -1m, 100m);
        h.Change(position, 3m, 100m, exit);
        Assert.Equal(6m, Assert.Single(h.Modified, item => item.Order == order).Quantity?.Value);
        ((IOrderEventObserver)exit).OnOrderEvent(new OrderModifyRejected(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, order.VenueOrderId, null, "resize refused", Guid.NewGuid(), default, default));
        Assert.Equal(3, h.Orders.Count);
        Assert.Equal(5m, h.Orders[^1].Quantity.Value);
        Assert.Same(order, Assert.Single(h.Canceled));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_refused_exit_replacement_keeps_the_original_protection_until_acceptance(bool stop)
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var exit = h.Create("risk.exit");
        var observer = (IOrderEventObserver)exit;
        h.Eval(exit, 1, new() { ["position"] = position.Id });
        Order original = h.Orders[stop ? 0 : 1];
        h.Change(position, 1m, 100m, exit);

        void RefuseResize() => observer.OnOrderEvent(new OrderModifyRejected(original.ModuleHostId,
            original.StrategyId, original.MarketKey, original.ClientOrderId, original.VenueOrderId,
            null, "resize refused", Guid.NewGuid(), default, default));

        h.OnSubmit = replacement =>
        {
            replacement.Apply(new OrderRejected(replacement.ModuleHostId, replacement.StrategyId, replacement.MarketKey,
                replacement.ClientOrderId, position.AccountId, "replacement refused", Guid.NewGuid(), default, default));
            h.Store.UpdateOrder(replacement);
            observer.OnOrderEvent(replacement.LastEvent);
        };
        RefuseResize();
        Assert.Equal(OrderStatus.Rejected, h.Orders[^1].Status);
        Assert.Empty(h.Canceled);

        h.OnSubmit = order => MarkSubmitted(h, order, position.AccountId);
        h.Eval(exit, 2);
        RefuseResize();
        RefuseResize();
        Assert.Equal(4, h.Orders.Count);
        Assert.Empty(h.Canceled);
        Order pending = h.Orders[^1];
        Accept(h, pending);
        observer.OnOrderEvent(pending.LastEvent);
        observer.OnOrderEvent(pending.LastEvent);
        Assert.Same(original, Assert.Single(h.Canceled));
        Assert.Equal(2m, pending.Quantity.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_late_replacement_ack_keeps_the_exit_resized_for_a_second_scale_in(bool stop)
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var exit = h.Create("risk.exit");
        var observer = (IOrderEventObserver)exit;
        h.Eval(exit, 1, new() { ["position"] = position.Id });
        Order original = h.Orders[stop ? 0 : 1];
        h.Change(position, 1m, 100m, exit);
        h.OnSubmit = order => MarkSubmitted(h, order, position.AccountId);
        observer.OnOrderEvent(new OrderModifyRejected(original.ModuleHostId, original.StrategyId, original.MarketKey,
            original.ClientOrderId, original.VenueOrderId, null, "resize refused", Guid.NewGuid(), default, default));
        Order pending = h.Orders[^1];
        Assert.Equal(2m, pending.LeavesQuantity.Value);

        h.Change(position, 1m, 100m, exit);
        var resize = h.Modified.Last(request => request.Order == original);
        original.Apply(new OrderUpdated(original.ModuleHostId, original.StrategyId, original.MarketKey, original.ClientOrderId,
            original.VenueOrderId, original.AccountId, resize.Quantity!.Value, null, null, Guid.NewGuid(), default, default));
        h.Store.UpdateOrder(original);
        Assert.Equal(3m, original.LeavesQuantity.Value);
        Accept(h, pending);
        observer.OnOrderEvent(pending.LastEvent);
        Assert.Same(pending, Assert.Single(h.Canceled));

        h.Modified.Clear();
        h.Change(position, -1m, 100m, exit);
        Assert.Contains(h.Modified, request => request.Order == original && request.Quantity?.Value == 2m);
    }

    [Theory]
    [InlineData("risk.exit", 0)]
    [InlineData("risk.exit", -1)]
    [InlineData("act.trail", 0)]
    [InlineData("act.trail", -1)]
    public void No_trailing_amendment_without_positive_atr(string kind, int value)
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var exit = h.Create("risk.exit", new { trail = new { to = "atr", value = 1m } });
        h.Eval(exit, 1, new() { ["position"] = position.Id });
        var node = kind == "risk.exit" ? exit : h.Create(kind, new { distance = new { unit = "atr", value = 1m } });
        h.Eval(node, 2, new() { ["enable"] = true, ["reference"] = 103m, ["atr"] = value == 0 ? null : value }, h.Candle(2, 103m));
        Assert.Empty(h.Modified);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1)]
    public void Rounded_stop_remains_behind_entry_for_nonpositive_atr_and_subtick_offsets(int atr)
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var exit = h.Create("risk.exit", new { stop = new { anchor = "entry", offset = new { unit = "price", value = atr == 1 ? .001m : 0m } } });
        var result = h.Eval(exit, 1, new() { ["position"] = position.Id, ["atr"] = atr });
        Assert.Equal(99m, result["stop"]);
        Assert.Equal(102m, result["target"]);
    }

    [Fact]
    public void Exit_offset_defaults_to_one_atr()
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var exit = h.Create("risk.exit", new { stop = new { offset = new { value = 2m } } });
        var result = h.Eval(exit, 1, new() { ["position"] = position.Id, ["stopLevel"] = 95m, ["atr"] = 3m });
        Assert.Equal(89m, result["stop"]);
    }

    [Fact]
    public void Trail_afterR_is_an_activation_threshold()
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var exit = h.Create("risk.exit", new { trail = new { to = "atr", afterR = 2, value = 1m } });
        h.Eval(exit, 1, new() { ["position"] = position.Id });
        h.Eval(exit, 2, new() { ["atr"] = 3m }, h.Candle(2, 103m));
        h.Eval(exit, 3, new() { ["atr"] = .1m }, h.Candle(3, 101m));
        Assert.Equal(2, h.Modified.Count);
        Assert.Equal(100.9m, h.Modified[^1].Trigger?.Value);
    }

    [Fact]
    public void Trailing_never_loosens_an_externally_tightened_trigger()
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var exit = h.Create("risk.exit");
        h.Eval(exit, 1, new() { ["position"] = position.Id });
        var stop = h.Orders[0];
        stop.Apply(new OrderUpdated(stop.ModuleHostId, stop.StrategyId, stop.MarketKey, stop.ClientOrderId, stop.VenueOrderId,
            stop.AccountId, stop.Quantity, null, h.Market.MakePrice(101m), Guid.NewGuid(), default, default));
        h.Store.UpdateOrder(stop);
        var result = h.Eval(exit, 2, bar: h.Candle(2, 103m));
        Assert.Empty(h.Modified);
        Assert.Equal(101m, result["stop"]);
    }

    [Theory]
    [InlineData("act.moveStop")]
    [InlineData("act.trail")]
    public void Stop_limit_amendments_keep_the_original_spread(string kind)
    {
        using NodeHarness h = Started();
        var order = h.OrderFactory.StopLimit(h.Market.Id, OrderSide.Sell, h.Market.MakeQuantity(1m),
            h.Market.MakePrice(88m), h.Market.MakePrice(90m), reduceOnly: true);
        h.SubmitOrder(order);
        h.Eval(h.Create(kind), 1, new() { ["reference"] = 100m, ["enable"] = true, ["trigger"] = true, ["price"] = 99m });
        var amend = Assert.Single(h.Modified);
        Assert.Equal(99m, amend.Trigger?.Value);
        Assert.Equal(97m, amend.Price?.Value);
    }
}
