using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

public sealed class BatchTwoActionTests
{
    private static NodeHarness Lots(decimal minimum = 1m, decimal? floor = null, decimal? cap = null)
    {
        CurrencyPair market = new(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol("STEP"), Fixtures.Sim),
            AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
            BaseCurrency = Currencies.BTC, QuoteCurrency = Currencies.USD,
            PricePrecision = 0, PriceIncrement = new Price(1, 0), SizePrecision = 0, SizeIncrement = new Quantity(1, 0),
            MinQuantity = new Quantity(minimum, 0), MaxQuantity = new Quantity(1000, 0),
            MinNotional = floor is { } low ? new Money(low, Currencies.USD) : null,
            MaxNotional = cap is { } high ? new Money(high, Currencies.USD) : null,
        });
        return new NodeHarness(market);
    }

    private static Dictionary<string, object?> Fire(decimal size = 2m) => new()
    {
        ["trigger"] = true, ["quantity"] = size, ["entry"] = 100m, ["target"] = 110m, ["stop"] = 90m,
        ["enable"] = true, ["from"] = 90m, ["to"] = 100m,
    };

    private static void Submitted(NodeHarness h, Order order)
    {
        order.Apply(new OrderSubmitted(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, new AccountId("SIM-001"), Guid.NewGuid(), default, default));
        h.Store.UpdateOrder(order);
    }

    private static void Reject(NodeHarness h, INodeEvaluator node, Order order)
    {
        var rejection = new OrderRejected(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, new AccountId("SIM-001"), "venue refusal", Guid.NewGuid(), default, default);
        order.Apply(rejection);
        h.Store.UpdateOrder(order);
        ((IOrderEventObserver)node).OnOrderEvent(rejection);
    }

    private static void Pending(NodeHarness h, Order order, bool cancel)
    {
        order.Apply(cancel
            ? new OrderPendingCancel(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                order.VenueOrderId, order.AccountId, Guid.NewGuid(), default, default)
            : new OrderPendingUpdate(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId,
                order.VenueOrderId, order.AccountId, Guid.NewGuid(), default, default));
        h.Store.UpdateOrder(order);
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(1, 150)]
    public void Issue3497_EachLadderRungHasToClearBothVenueFloors(int minimum, int notional)
    {
        using var h = Lots(minimum, notional);
        h.Eval(h.Create("act.ladder", new { levels = 2 }), 1, Fire());
        Assert.Empty(h.Orders);
        h.Eval(h.Create("act.ladder", new { levels = 2 }), 2, Fire(4m));
        Assert.Equal(2, h.Orders.Count);
    }

    [Fact]
    public void Issue3589_ImmediateLadderCompletionsCountOnPlacementExactlyOnce()
    {
        using var h = Lots();
        var n = h.Create("act.ladder", new { levels = 2 });
        h.OnSubmit = o => h.Execute(n, o, o.Quantity.Value, o.Price!.Value.Value);
        var placed = h.Eval(n, 1, Fire());
        Assert.Equal(2m, placed["filledCount"]);
        Assert.Equal(false, placed["working"]);
        Assert.Equal(2m, h.Eval(n, 2)["filledCount"]);
    }

    [Fact]
    public void Issue3932_DisarmRelaysCancellationBeforeDelayedAcknowledgement()
    {
        using var h = Lots();
        var n = h.Create("act.grid", new { levels = 2, sizePerLevel = 1m, profitPerGrid = 2m });
        h.OnSubmit = o => Submitted(h, o);
        h.Eval(n, 1, Fire());
        Assert.Equal(2, h.Orders.Count);
        h.Eval(n, 2, new() { ["enable"] = false });
        Assert.Equal(h.Orders, h.Canceled);
        foreach (var o in h.Canceled)
        {
            Batch1NodeServices.Accept(h, o);
            h.Cancel(n, o);
        }
        Assert.Empty(h.Cache.OrdersOpen());
    }

    [Fact]
    public void GridExitsOnlyTheTradableBaseReceivedByThatLevel()
    {
        using var h = new NodeHarness();
        var grid = h.Create("act.grid", new { levels = 2, sizePerLevel = 0.01m, profitPerGrid = 2m });
        h.Eval(grid, 1, Fire());
        var entry = h.Orders[0];
        foreach (decimal size in new[] { 0.004m, 0.006m })
        {
            var fill = h.Fill(size, 90m, new PositionId("grid-long"), order: entry) with
            {
                Commission = new Money(size * 0.001m, Currencies.BTC),
            };
            entry.Apply(fill);
            h.Store.UpdateOrder(entry);
            ((IOrderEventObserver)grid).OnOrderEvent(fill);
        }

        h.Eval(grid, 2, Fire());
        var exit = Assert.Single(h.Orders, o => o.IsSell);
        Assert.Equal(0.00999m, exit.Quantity.Value);
        h.Execute(grid, exit, exit.Quantity.Value, 91.80m);
        h.Eval(grid, 3, Fire());
        Assert.True(h.Orders[^1].IsBuy);
        Assert.Equal(0.01m, h.Orders[^1].Quantity.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void GridDoesNotRearmBelowTheExitMinimumUntilReset(int lots)
    {
        using var h = Lots(minimum: lots);
        var settings = new { levels = 2, sizePerLevel = lots, profitPerGrid = 2m };
        var grid = h.Create("act.grid", settings);
        h.Eval(grid, 1, Fire());
        Assert.Equal(2, h.Orders.Count);
        foreach (var entry in h.Orders)
        {
            var fill = h.Fill(lots, entry.Price!.Value.Value, new PositionId("grid-long"), order: entry) with
            {
                Commission = new Money(0.001m, Currencies.BTC),
            };
            entry.Apply(fill);
            h.Store.UpdateOrder(entry);
            ((IOrderEventObserver)grid).OnOrderEvent(fill);
        }

        h.Eval(grid, 2, Fire());
        h.Eval(grid, 3, Fire());
        Assert.Equal(2, h.Orders.Count);
        grid = h.Restart(grid, "act.grid", settings);
        h.Eval(grid, 4, Fire());
        Assert.Equal(2, h.Orders.Count);

        h.Eval(grid, 5, new() { ["enable"] = false });
        h.Eval(grid, 6, Fire());
        Assert.Equal(4, h.Orders.Count);
        Assert.All(h.Orders, order => Assert.True(order.IsBuy));
    }

    [Fact]
    public void Issue3948_ProfitCannotRoundBackOntoTheEntryTick()
    {
        using var h = Lots();
        h.Eval(h.Create("act.grid", new { levels = 2, sizePerLevel = 1m, profitPerGrid = 0.1m }), 1, Fire());
        Assert.Empty(h.Orders);
        h.Eval(h.Create("act.grid", new { levels = 2, sizePerLevel = 1m, profitPerGrid = 2m }), 2, Fire());
        Assert.Equal(2, h.Orders.Count);
    }

    [Fact]
    public void Issue4021_SubmittedOrdersConsumeRiskCapacity()
    {
        using var h = Lots();
        var n = h.Create("risk.maxOrders", new { max = 1 });
        var order = h.OrderFactory.Limit(h.Market.Id, OrderSide.Buy, h.Market.MakeQuantity(1), h.Market.MakePrice(99));
        h.SubmitOrder(order);
        Submitted(h, order);
        Assert.Equal(false, h.Eval(n, 1)["ok"]);
        h.Cancel(h.Create("act.order"), order);
        Assert.Equal(true, h.Eval(n, 2)["ok"]);
    }

    [Fact]
    public void Issue4207_ClosedBracketPulseSurvivesCheckpointExactlyOnce()
    {
        using var h = Lots();
        var n = h.Create("act.bracket");
        h.Eval(n, 1, Fire());
        h.Execute(n, h.Orders[0], 2m, 100m);
        ((IPositionEventObserver)n).OnPositionEvent(h.CloseEvent() with { PositionId = new PositionId("filled") });
        var next = h.Restart(n, "act.bracket");
        Assert.Equal(true, h.Eval(next, 2)["closed"]);
        Assert.Equal(false, h.Eval(next, 3)["closed"]);
    }

    [Fact]
    public void Issue4274_PendingLimitsAreExcludedFromRepricing()
    {
        using var h = Lots();
        h.OnSubmit = o => Batch1NodeServices.Accept(h, o);
        h.Eval(h.Create("act.ladder", new { levels = 3 }), 1, Fire(6m));
        Pending(h, h.Orders[0], true);
        Pending(h, h.Orders[1], false);
        h.Eval(h.Create("act.modify"), 2, new() { ["trigger"] = true, ["price"] = 104m });
        Assert.Same(h.Orders[2], Assert.Single(h.Modified).Order);
    }

    [Fact]
    public void Issue4279_RetriggerReportsOldBracketFillAndNewSubmission()
    {
        using var h = Lots();
        var n = h.Create("act.bracket");
        h.Eval(n, 1, Fire());
        h.Eval(n, 2);
        h.Execute(n, h.Orders[0], 2m, 100m);
        var result = h.Eval(n, 3, Fire());
        Assert.Equal(6, h.Orders.Count);
        Assert.Equal(true, result["submitted"]);
        Assert.Equal(true, result["filled"]);
        Assert.Equal(false, h.Eval(n, 4)["filled"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue4283_CloseReportsPriorResultBeforeReplacingTheTracker(bool reject)
    {
        using var h = Lots();
        h.Open(2m, 100m);
        var n = h.Create("act.close");
        h.Eval(n, 1, Fire());
        h.Eval(n, 2);
        if (reject) { Reject(h, n, h.Orders[0]); }
        else { h.Execute(n, h.Orders[0], 2m, 94m); }
        var result = h.Eval(n, 3, Fire());
        Assert.Equal(2, h.Orders.Count);
        if (reject) { Assert.Contains(h.Decisions, d => d.Kind == "rejected" && d.Message.Contains("venue refusal", StringComparison.Ordinal)); }
        else
        {
            Assert.Equal(true, result["filled"]);
            Assert.Equal(94m, result["fillPrice"]);
        }
    }

    [Fact]
    public void Issue4285_SafetyLadderStopsBeforeNonpositivePrices()
    {
        using var h = Lots();
        h.Open(1m, 100m);
        var n = h.Create("act.dca", new { count = 4, stepScale = 2m, firstStep = new { unit = "price", value = 50m } });
        h.Eval(n, 1, new() { ["trigger"] = true });
        Assert.Equal(50m, Assert.Single(h.Orders).Price?.Value);
    }

    [Fact]
    public void Issue4391_SynchronousDcaCompletionIsNotLostOnPositionClosure()
    {
        using var h = Lots();
        var position = h.Open(2m, 100m);
        var n = h.Create("act.dca", new { count = 1 });
        h.OnSubmit = o => h.Execute(n, o, 2m, 99m);
        var placed = h.Eval(n, 1, new() { ["trigger"] = true });
        Assert.Equal(1m, placed["filledCount"]);
        Assert.Equal(0m, placed["remaining"]);
        h.Change(position, -2m, 98m, n);
        Assert.Equal(1m, h.Eval(n, 2)["filledCount"]);
    }

    [Fact]
    public void Issue4410_AgeAndExplicitCancelCannotRepeatAnOutstandingRequest()
    {
        using var h = Lots();
        h.OnSubmit = o => Batch1NodeServices.Accept(h, o);
        var n = h.Create("act.order", new { orderType = "limit", cancelAfterBars = 1 });
        h.Eval(n, 1, Fire());
        h.Eval(n, 2);
        Pending(h, Assert.Single(h.Canceled), true);
        h.Eval(n, 3);
        h.Eval(h.Create("act.cancel"), 4, Fire());
        Assert.Single(h.Canceled);
    }

    [Fact]
    public void Issue4515_CanceledRemainderDoesNotReleaseTheFilledShareOfTheBudget()
    {
        using var h = Lots();
        h.Open(2m, 100m);
        var n = h.Create("act.dca", new { tif = "ioc", count = 2, maxTotalSize = 4m, volumeScale = 1m });
        h.OnSubmit = o =>
        {
            if (h.Orders.Count != 1) { return; }
            h.Execute(n, o, 1m, 99m);
            h.Cancel(n, o);
        };
        h.Eval(n, 1, new() { ["trigger"] = true });
        Assert.Equal(1m, Assert.Single(h.Orders).FilledQuantity.Value);
    }

    [Theory]
    [InlineData("buy", 100, 0, 110)]
    [InlineData("buy", 0, -5, 110)]
    [InlineData("sell", 100, 105, -1)]
    public void Issue4541_EachBracketComponentMustBePositive(string side, int entry, int stop, int target)
    {
        using var h = Lots();
        var n = h.Create("act.bracket", new { side });
        h.Eval(n, 1, new() { ["trigger"] = true, ["entry"] = (decimal)entry, ["stop"] = (decimal)stop,
            ["target"] = (decimal)target, ["quantity"] = 1m });
        Assert.Empty(h.Orders);
        h.Eval(h.Create("act.bracket"), 2, Fire());
        Assert.Equal(3, h.Orders.Count);
    }

    [Fact]
    public void Issue4543_GridSkipsNonpositiveTicksWithoutANotionalFloor()
    {
        using var h = Lots();
        var n = h.Create("act.grid", new { levels = 3, sizePerLevel = 1m, profitPerGrid = 1m });
        h.Eval(n, 1, new() { ["enable"] = true, ["from"] = -100m, ["to"] = 100m });
        Assert.Equal(100m, Assert.Single(h.Orders).Price?.Value);
    }

    [Fact]
    public void Issue4579_LadderSkipsNonpositiveTicksButRetainsEligibleLevels()
    {
        using var h = Lots();
        var n = h.Create("act.ladder", new { levels = 3 });
        h.Eval(n, 1, new() { ["trigger"] = true, ["quantity"] = 3m, ["from"] = -10m, ["to"] = 10m });
        Assert.Equal(10m, Assert.Single(h.Orders).Price?.Value);
    }

    [Theory]
    [InlineData("act.modify")]
    [InlineData("act.moveStop")]
    [InlineData("act.trail")]
    public void Issue4581_AmendmentsCannotMoveToZero(string kind)
    {
        using var h = Lots();
        h.OnSubmit = o => Batch1NodeServices.Accept(h, o);
        if (kind == "act.modify")
        {
            h.SubmitOrder(h.OrderFactory.Limit(h.Market.Id, OrderSide.Buy, h.Market.MakeQuantity(1), h.Market.MakePrice(90)));
        }
        else
        {
            h.SubmitOrder(h.OrderFactory.StopMarket(h.Market.Id, OrderSide.Buy, h.Market.MakeQuantity(1), h.Market.MakePrice(90), reduceOnly: true));
        }
        var n = h.Create(kind, new { distance = new { unit = "price", value = 0m } });
        h.Eval(n, 1, new() { ["trigger"] = true, ["enable"] = true, ["price"] = 0m, ["reference"] = 0m });
        Assert.Empty(h.Modified);
        Assert.Equal(90m, (h.Orders[0].Price ?? h.Orders[0].TriggerPrice)?.Value);
    }

    [Fact]
    public void Issue4799_ScaleOutRequiresAnActualOrder()
    {
        using var h = Lots();
        h.Open(1m, 100m);
        var tiny = h.Create("act.scaleOut", new { fraction = 1m });
        Assert.Equal(false, h.Eval(tiny, 1, Fire())["done"]);
        Assert.Empty(h.Orders);
        var all = h.Create("act.scaleOut", new { fraction = 100m });
        h.OnSubmit = o => h.Execute(all, o, 1m, 98m);
        var result = h.Eval(all, 2, Fire());
        Assert.Equal(true, result["done"]);
        Assert.Equal(true, result["filled"]);
    }

    [Theory]
    [InlineData("act.bracket", 1)]
    [InlineData("act.bracket", 2)]
    [InlineData("act.close", 1)]
    [InlineData("act.close", 2)]
    public void Issue5032_SynchronousTrackerDistinguishesTerminalFromPartialFills(string type, int size)
    {
        using var h = Lots();
        if (type == "act.close") { h.Open(2m, 100m); }
        var n = h.Create(type);
        h.OnSubmit = o => { if (h.Orders.Count == 1) { h.Execute(n, o, size, 100m); } };
        h.Eval(n, 1, Fire());
        var state = ((IStatefulNode)n).SaveState();
        var order = state.TryGetProperty("entry", out var entry) ? entry : state.TryGetProperty("order", out var close) ? close : state;
        Assert.Equal(size == 1, order.GetProperty("working").GetBoolean());
    }

    [Fact]
    public void Issue5467_RejectedGridDoesNotResubmitUntilItRearms()
    {
        using var h = Lots();
        var n = h.Create("act.grid", new { levels = 2, sizePerLevel = 1m, profitPerGrid = 2m });
        h.OnSubmit = o => Reject(h, n, o);
        for (int i = 1; i <= 3; i++) { h.Eval(n, i, Fire()); }
        Assert.Equal(2, h.Orders.Count);
        h.Eval(n, 4, new() { ["enable"] = false });
        h.Eval(n, 5, Fire());
        Assert.Equal(4, h.Orders.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Issue5706_GridTracksTheTerminalFillBeforeTheNextFrame(int size)
    {
        using var h = Lots();
        var n = h.Create("act.grid", new { levels = 2, sizePerLevel = 2m, profitPerGrid = 2m });
        h.Eval(n, 1, Fire());
        h.Execute(n, h.Orders[0], size, 90m);
        var level = ((IStatefulNode)n).SaveState().GetProperty("levels")[0];
        Assert.Equal(size == 1, level.GetProperty("entry").GetProperty("working").GetBoolean());
    }

    [Fact]
    public void Issue5894_SizeIsClippedToAWholeLotBelowTheNotionalCap()
    {
        using var h = Lots(cap: 255m);
        var n = h.Create("act.order", new { orderType = "limit", sizing = new { mode = "fixed", value = 10m } });
        h.Eval(n, 1, new() { ["trigger"] = true, ["price"] = 100m });
        Assert.Equal(2m, Assert.Single(h.Orders).Quantity.Value);
    }

    [Fact]
    public void Issue5898_ScaleOutCannotStrandAnUntradeableResidual()
    {
        using var h = Lots(minimum: 2m);
        h.Open(4m, 100m);
        var n = h.Create("act.scaleOut", new { fraction = 75m });
        h.Eval(n, 1, Fire());
        Assert.Empty(h.Orders);
        h.Eval(h.Create("act.scaleOut", new { fraction = 50m }), 2, Fire());
        Assert.Equal(2m, Assert.Single(h.Orders).Quantity.Value);
    }

    [Theory]
    [InlineData("limit", 96)]
    [InlineData("stopMarket", 104)]
    public void Issue5916_WiredAtrMustBeAvailableBeforePricing(string kind, int expected)
    {
        using var h = Lots();
        var n = h.Create("act.order", new { orderType = kind, offset = new { unit = "atr", value = 2m } }, ["atr"]);
        h.Eval(n, 1, new() { ["trigger"] = true, ["price"] = 100m, ["atr"] = null, ["quantity"] = 1m });
        Assert.Empty(h.Orders);
        h.Eval(n, 2);
        h.Eval(n, 3, new() { ["trigger"] = true, ["price"] = 100m, ["atr"] = 2m, ["quantity"] = 1m });
        var order = Assert.Single(h.Orders);
        Assert.Equal(expected, (order.Price ?? order.TriggerPrice)?.Value);
    }
}
