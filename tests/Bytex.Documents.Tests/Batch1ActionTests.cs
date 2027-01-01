using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

public sealed class Batch1ActionTests
{
    private static InstrumentSpec Spec(string symbol, decimal tick = .01m) => new()
    {
        Id = new MarketKey(new Symbol(symbol), Fixtures.Sim), AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot, QuoteCurrency = Currencies.USD, BaseCurrency = Currencies.BTC,
        PricePrecision = 2, SizePrecision = 0, PriceIncrement = new Price(tick, 2), SizeIncrement = new Quantity(1m, 0),
    };

    private static NodeHarness Venue()
    {
        NodeHarness h = new();
        h.OnSubmit = order => Batch1NodeServices.Accept(h, order);
        return h;
    }

    private static Dictionary<string, object?> Ladder(bool fire) => new()
    {
        ["enable"] = fire, ["trigger"] = fire, ["quantity"] = 2m, ["from"] = 90m, ["to"] = 100m,
    };

    [Theory]
    [InlineData(50, false)]
    [InlineData(51, true)]
    public void Issue3678_Inverse_loss_is_compared_to_its_quote_currency_limit(int limit, bool allow)
    {
        var spec = Spec("XBTUSD") with { InstrumentClass = InstrumentClass.Swap, IsInverse = true, SettlementCurrency = Currencies.BTC };
        using NodeHarness h = new(new CryptoPerpetual(spec));
        var exit = h.Create("risk.dailyLoss", new { limit });
        var p = h.Open(100m, 100m);
        h.Eval(exit, 0);
        h.Store.AddQuoteTick(new QuoteTick(h.Market.Id, h.Market.MakePrice(50m), h.Market.MakePrice(50m),
            h.Market.MakeQuantity(100m), h.Market.MakeQuantity(100m), default, default));
        h.Change(p, -100m, 50m, exit);
        Assert.Equal(-1m, p.RealizedPnl.Amount);
        var state = h.Eval(exit, 2, bar: h.Candle(2, 50m));
        Assert.Equal(-50m, state["todayPnl"]);
        Assert.Equal(allow, state["ok"]);
    }

    [Theory]
    [InlineData("risk.exit")]
    [InlineData("act.dca")]
    public void Issue3525_Cross_market_position_input_cannot_route_orders_on_this_market(string type)
    {
        using NodeHarness h = Venue();
        using NodeHarness foreign = new(new CurrencyPair(Spec("OTHER")));
        h.Open(1m, 100m);
        foreign.Open(1m, 100m);
        var other = foreign.Open(3m, 99m);
        h.Store.AddPosition(other);
        var n = h.Create(type, new { count = 1 });
        h.Eval(n, 1, new() { ["position"] = other.Id, ["trigger"] = true });
        Assert.Empty(h.Orders);
    }

    [Fact]
    public void Issue3555_Missing_free_balance_blocks_a_positive_percentage_ceiling()
    {
        using NodeHarness h = new();
        var n = h.Create("risk.sizing", new { sizing = new { mode = "fixed", value = 2m, maxPercentOfBalance = 5m } });
        var output = h.Eval(n, 1, new() { ["entry"] = 100m });
        Assert.Equal(false, output["ok"]);
        Assert.False(output.ContainsKey("quantity"));
        var usd = h.Market.SettlementCurrency;
        var state = new AccountState(new AccountId("SIM-001"), AccountType.Cash, usd, true,
            [AccountBalance.Of(new Money(1000m, usd), Money.Zero(usd))], [], new Dictionary<string, string>(),
            Guid.NewGuid(), default, default);
        h.Store.AddAccount(new CashAccount(state));
        var retry = h.Eval(n, 2, new() { ["entry"] = 100m });
        Assert.Equal(true, retry["ok"]);
        Assert.Equal(.5m, retry["quantity"]);
    }

    [Fact]
    public void Issue3556_Grid_profit_order_can_only_reduce_the_position()
    {
        using NodeHarness h = Venue();
        var n = h.Create("act.grid", new { levels = 2, sizePerLevel = 1m });
        h.Eval(n, 0, Ladder(true));
        h.Execute(n, h.Orders[0], 1m, 90m);
        h.Eval(n, 1, Ladder(true));
        var profit = Assert.Single(h.Orders, o => o.Tags.Contains("grid:exit"));
        Assert.True(profit.IsReduceOnly);
    }

    private static Order OpeningRemainder(NodeHarness h, out Position p)
    {
        var entry = h.OrderFactory.Limit(h.Market.Id, OrderSide.Buy, h.Market.MakeQuantity(3), h.Market.MakePrice(100));
        h.SubmitOrder(entry);
        var fill = h.Fill(1m, 100m, new PositionId("partial-entry"), order: entry);
        entry.Apply(fill);
        h.Store.UpdateOrder(entry);
        p = new Position(h.Market, fill);
        h.Store.AddPosition(p);
        return entry;
    }

    private static void ExecuteOnPosition(NodeHarness h, Order order, Position position, decimal change)
    {
        var fill = h.Fill(change, 100m, position.Id, order: order);
        order.Apply(fill);
        position.Apply(fill);
        h.Store.UpdateOrder(order);
        h.Store.UpdatePosition(position);
    }

    [Fact]
    public void Close_pulses_only_after_the_last_fill_of_a_multi_frame_exit()
    {
        using NodeHarness h = Venue();
        var position = h.Open(2m, 100m);
        var close = h.Create("act.close");
        void Fill(Order order, decimal price)
        {
            var fill = h.Fill(-1m, price, position.Id, order: order);
            order.Apply(fill);
            position.Apply(fill);
            h.Store.UpdateOrder(order);
            h.Store.UpdatePosition(position);
            ((IOrderEventObserver)close).OnOrderEvent(fill);
        }
        h.OnSubmit = order =>
        {
            Batch1NodeServices.Accept(h, order);
            Fill(order, 98m);
        };

        var first = h.Eval(close, 1, new() { ["trigger"] = true });
        Assert.True(position.IsOpen);
        Assert.Equal(false, first["filled"]);
        Assert.False(first.ContainsKey("fillPrice"));

        close = h.Restart(close, "act.close");
        Fill(Assert.Single(h.Orders), 96m);
        var last = h.Eval(close, 2);
        Assert.True(position.IsClosed);
        Assert.Equal(true, last["filled"]);
        Assert.Equal(97m, last["fillPrice"]);
        Assert.Equal(false, h.Eval(close, 3)["filled"]);
    }

    [Fact]
    public void A_legacy_pending_fill_without_a_cached_order_does_not_prove_completion()
    {
        using NodeHarness h = Venue();
        var close = h.Create("act.close");
        var legacy = new TrackedOrder { Id = new("old"), PendingFilled = true, FilledQuantity = 1m, FillPrice = 98m };
        ((IStatefulNode)close).LoadState(legacy.Save());

        var result = h.Eval(close, 1);
        Assert.Equal(false, result["filled"]);
        Assert.False(result.ContainsKey("fillPrice"));
    }

    [Theory]
    [InlineData(OrderStatus.Canceled)]
    [InlineData(OrderStatus.Expired)]
    [InlineData(OrderStatus.Filled)]
    public void Restored_close_requires_a_complete_fill_after_cache_eviction(OrderStatus terminal)
    {
        using NodeHarness h = Venue();
        h.Open(2m, 100m);
        var close = h.Create("act.close");
        h.Eval(close, 1, new() { ["trigger"] = true });
        var order = Assert.Single(h.Orders);
        h.Execute(close, order, 1m, 98m);
        if (terminal == OrderStatus.Filled)
        {
            h.Execute(close, order, 1m, 96m);
        }
        else if (terminal == OrderStatus.Expired)
        {
            var expiry = new OrderExpired(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                order.VenueOrderId, order.AccountId, Guid.Empty, default, default);
            order.Apply(expiry);
            h.Store.UpdateOrder(order);
            ((IOrderEventObserver)close).OnOrderEvent(expiry);
        }
        else
        {
            h.Cancel(close, order);
        }
        Assert.Equal(terminal, order.Status);
        h.Store.Reset();
        close = h.Restart(close, "act.close");

        var result = h.Eval(close, 2);
        Assert.Equal(terminal == OrderStatus.Filled, result["filled"]);
        if (terminal == OrderStatus.Filled) { Assert.Equal(97m, result["fillPrice"]); }
        else { Assert.False(result.ContainsKey("fillPrice")); }
        Assert.Equal(false, h.Eval(close, 3)["filled"]);
    }

    [Fact]
    public void Issue5730_Time_stop_cancels_the_remainder_of_its_opening_order()
    {
        using NodeHarness h = Venue();
        var entry = OpeningRemainder(h, out var p);
        var n = h.Create("risk.exit", new { timeStopBars = 1 });
        h.Eval(n, 0, new() { ["position"] = p.Id });
        h.Eval(n, 1);
        Assert.Contains(entry, h.Canceled);
        Assert.Equal(0, h.CloseRequests);
        ExecuteOnPosition(h, entry, p, 1m);
        h.Cancel(n, entry);
        h.OnClose = () => h.Change(p, -p.Quantity.Value, 100m, n);
        h.Eval(n, 2);
        Assert.Equal(1, h.CloseRequests);
        Assert.True(p.IsClosed);
        Assert.Equal(OrderStatus.Canceled, entry.Status);
    }

    [Fact]
    public void Issue5732_Close_cancels_the_entry_remainder_before_flattening()
    {
        using NodeHarness h = Venue();
        var entry = OpeningRemainder(h, out var p);
        var close = h.Create("act.close");
        h.Eval(close, 1, new() { ["trigger"] = true });
        Assert.Contains(entry, h.Canceled);
        Assert.DoesNotContain(h.Orders, o => o.IsReduceOnly);
        ExecuteOnPosition(h, entry, p, 1m);
        h.Cancel(close, entry);
        h.Eval(close, 2);
        var reduction = Assert.Single(h.Orders, o => o.IsReduceOnly);
        Assert.Equal(p.Quantity, reduction.Quantity);
        ExecuteOnPosition(h, reduction, p, -reduction.Quantity.Value);
        Assert.True(p.IsClosed);
        Assert.Equal(OrderStatus.Canceled, entry.Status);
    }

    [Fact]
    public void Issue5834_Order_node_reprices_with_the_latest_instrument()
    {
        using NodeHarness h = new(new CurrencyPair(Spec("TICK")));
        var node = h.Create("act.order", new { orderType = "limit", onlyWhenFlat = false });
        var replacement = new CurrencyPair(Spec("TICK", 1m) with { PricePrecision = 0, PriceIncrement = new Price(1m, 0) });
        h.Store.AddInstrument(replacement);
        h.Eval(node, 1, new() { ["trigger"] = true, ["quantity"] = 1m, ["price"] = 100.25m });
        Assert.Equal(replacement.MakePrice(100.25m), Assert.Single(h.Orders).Price);
    }

    [Fact]
    public void Issue5957_Reconciliation_includes_missing_partial_fill_in_final_average()
    {
        using NodeHarness h = Venue();
        var o = h.OrderFactory.Limit(h.Market.Id, OrderSide.Buy, h.Market.MakeQuantity(3m), h.Market.MakePrice(120m));
        h.SubmitOrder(o);
        var tracker = new TrackedOrder();
        tracker.Track(o, 0);
        var pid = new PositionId("weighted");
        void Apply(decimal price, bool observe)
        {
            var fill = h.Fill(1m, price, pid, order: o);
            o.Apply(fill);
            h.Store.UpdateOrder(o);
            if (observe)
            {
                tracker.OnOrderEvent(fill, h.Cache);
            }
        }
        Apply(90m, true);
        var saved = tracker.Save();
        tracker = new TrackedOrder();
        tracker.Load(saved);
        Apply(120m, false);
        tracker.Refresh(h);
        Apply(105m, true);
        Assert.Equal(3m, tracker.FilledQuantity);
        Assert.Equal(105m, tracker.FillPrice);
    }

    private static void FillFor(NodeHarness h, INodeEvaluator n, Order o, PositionId pid)
    {
        var fill = h.Fill(o.Quantity.Value, o.Price!.Value.Value, pid, order: o);
        o.Apply(fill);
        h.Store.UpdateOrder(o);
        ((IOrderEventObserver)n).OnOrderEvent(fill);
    }

    [Fact]
    public void Issue5980_Ladder_selects_the_still_open_position_after_a_reentry()
    {
        using NodeHarness h = Venue();
        var n = h.Create("act.ladder", new { levels = 2 });
        h.Eval(n, 0, Ladder(true));
        var first = h.Open(1m, 90m);
        FillFor(h, n, h.Orders[0], first.Id);
        h.Change(first, -1m, 95m);
        var second = h.Open(1m, 100m);
        FillFor(h, n, h.Orders[1], second.Id);
        Assert.Equal(second.Id, h.Eval(n, 1)["position"]);
    }

    [Fact]
    public void Issue6003_A_position_increase_removes_unsafe_pending_dca_size()
    {
        using NodeHarness h = Venue();
        var p = h.Open(1m, 100m);
        var n = h.Create("act.dca", new { count = 2, volumeScale = 1m, maxTotalSize = 3m });
        h.Eval(n, 1, new() { ["trigger"] = true, ["position"] = p.Id });
        Assert.Equal(2, h.Orders.Count);
        h.Change(p, 1m, 99m, n);
        decimal remaining = h.Orders.Except(h.Canceled).Sum(o => o.LeavesQuantity.Value);
        Assert.True(p.Quantity.Value + remaining <= 3m);
    }

    [Fact]
    public void Issue6024_Ladder_rearm_preserves_the_completed_position_handoff()
    {
        using NodeHarness h = Venue();
        var n = h.Create("act.ladder", new { levels = 1 });
        h.Eval(n, 0, Ladder(true));
        h.Eval(n, 1, Ladder(false));
        var p = h.Open(2m, 90m);
        FillFor(h, n, h.Orders[0], p.Id);
        var results = h.Eval(n, 2, Ladder(true));
        Assert.Equal(2, h.Orders.Count);
        Assert.Equal(p.Id, results["position"]);
    }
}
