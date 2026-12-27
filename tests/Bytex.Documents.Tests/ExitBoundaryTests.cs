using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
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

    private static void Refuse(NodeHarness h, Order order)
    {
        UnixNanos time = UnixNanos.FromSeconds(60);
        AccountId account = new("SIM-001");
        order.Apply(new OrderSubmitted(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, account, Guid.NewGuid(), time, time));
        order.Apply(new OrderRejected(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, account, "refused", Guid.NewGuid(), time, time));
        h.Store.UpdateOrder(order);
    }

    // The default stop is 1% from the entry: 99 for a long, 101 for a short. The price is past it when the stop arrives.
    [Theory]
    [InlineData(1, 98)]
    [InlineData(-1, 102)]
    public void A_stop_refused_because_the_price_is_past_it_closes_the_position(int size, int price)
    {
        using NodeHarness h = new();
        h.OnSubmit = order =>
        {
            if (order.Type == OrderType.StopMarket)
            {
                Refuse(h, order);
            }
            else
            {
                Accept(h, order);
            }
        };
        var position = h.Open(size, 100m);
        var exit = h.Create("risk.exit");
        h.Eval(exit, 1, new() { ["position"] = position.Id }, bar: h.Candle(1, price));
        Order close = Assert.Single(h.Orders, o => o.Type == OrderType.Market);
        Assert.True(close.IsReduceOnly);
        Assert.Equal((size > 0 ? OrderSide.Sell : OrderSide.Buy, 1m), (close.Side, close.Quantity.Value));

        h.Eval(exit, 2, bar: h.Candle(2, price));
        Assert.Single(h.Orders, o => o.Type == OrderType.Market);
    }

    // A rate limit, say. The price has not reached the stop, so nothing may be closed; the stop is asked for again.
    [Fact]
    public void A_stop_refused_for_another_reason_is_placed_again()
    {
        using NodeHarness h = new();
        int refusals = 2;
        h.OnSubmit = order =>
        {
            if (order.Type == OrderType.StopMarket && refusals-- > 0)
            {
                Refuse(h, order);
            }
            else
            {
                Accept(h, order);
            }
        };
        var position = h.Open(1m, 100m);
        var exit = h.Create("risk.exit");
        h.Eval(exit, 1, new() { ["position"] = position.Id });
        h.Eval(exit, 2);
        h.Eval(exit, 3);
        Order[] stops = [.. h.Orders.Where(o => o.Type == OrderType.StopMarket)];
        Assert.Equal([99m, 99m, 99m], stops.Select(o => o.TriggerPrice!.Value.Value));
        Assert.True(stops[^1].IsOpen);
        Assert.DoesNotContain(h.Orders, o => o.Type == OrderType.Market);
    }

    // Live, the refusal arrives later, between two bars. Nothing waits for the next close.
    [Fact]
    public void A_refusal_between_bars_is_acted_on_at_once()
    {
        using NodeHarness h = new();
        h.OnSubmit = order =>
        {
            if (order.Type != OrderType.StopMarket)
            {
                Accept(h, order);
            }
        };
        var position = h.Open(1m, 100m);
        var exit = h.Create("risk.exit");
        h.Eval(exit, 1, new() { ["position"] = position.Id });
        Order stop = h.Orders.Single(o => o.Type == OrderType.StopMarket);
        Refuse(h, stop);
        h.Store.AddBar(h.Candle(2, 98m));
        ((IOrderEventObserver)exit).OnOrderEvent((OrderEvent)stop.LastEvent);
        Assert.Single(h.Orders, o => o.Type == OrderType.Market && o.IsReduceOnly);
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
