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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_overdue_time_stop_retries_only_the_failed_leg(bool withOtherLeg)
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var other = withOtherLeg ? h.Open(-2m, 100m) : null;
        var exit = h.Create("risk.exit", new { timeStopBars = 2 });
        var observer = (IOrderEventObserver)exit;
        h.Eval(exit, 1, new() { ["position"] = position.Id });
        List<MarketOrder> attempts = [];
        h.OnClose = leg =>
        {
            var close = h.OrderFactory.Market(leg.MarketKey, leg.Side.ClosingSide(), leg.Quantity, reduceOnly: true, tags: ["CLOSE"]);
            h.Store.AddOrder(close, leg.Id);
            observer.OnOrderEvent(close.InitEvent);
            if (leg == other)
            {
                Accept(h, close);
                return;
            }

            attempts.Add(close);
            if (attempts.Count == 1)
            {
                close.Apply(new OrderRejected(close.ModuleHostId, close.StrategyId, close.MarketKey,
                    close.ClientOrderId, position.AccountId, "venue busy", Guid.NewGuid(), default, default));
                h.Store.UpdateOrder(close);
                observer.OnOrderEvent(close.LastEvent);
            }
            else
            {
                Accept(h, close);
            }
        };

        h.Eval(exit, 3);
        h.Eval(exit, 3);
        Assert.Single(attempts);
        int firstRequests = h.CloseRequests;
        h.Eval(exit, 4);
        Assert.Equal(2, attempts.Count);
        Assert.Equal(firstRequests + 1, h.CloseRequests);
        if (other is not null)
        {
            Assert.Equal(OrderStatus.Accepted, Assert.Single(h.Store.OrdersForPosition(other.Id)).Status);
        }

        // A late notification for the first attempt cannot release the working retry.
        observer.OnOrderEvent(attempts[0].LastEvent);
        h.Eval(exit, 5);
        Assert.Equal(2, attempts.Count);
        MarketOrder working = attempts[1];
        working.Apply(new OrderCanceled(working.ModuleHostId, working.StrategyId, working.MarketKey,
            working.ClientOrderId, working.VenueOrderId, position.AccountId, Guid.NewGuid(), default, default));
        h.Store.UpdateOrder(working);
        observer.OnOrderEvent(working.LastEvent);
        h.Eval(exit, 6);
        h.Eval(exit, 7);
        Assert.Equal(3, attempts.Count);
        Assert.Equal(firstRequests + 2, h.CloseRequests);
        Assert.Empty(h.Canceled);
    }

    [Fact]
    public void A_synchronous_time_stop_releases_both_exits_and_pulses_once()
    {
        using NodeHarness h = Started();
        var position = h.Open(1m, 100m);
        var exit = h.Create("risk.exit", new { timeStopBars = 2 });
        h.Eval(exit, 1, new() { ["position"] = position.Id });
        h.OnClose = leg => h.Change(leg, -1m, 100m, exit);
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
