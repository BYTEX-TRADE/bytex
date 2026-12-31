using System.Reflection;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

public partial class DocumentFrameTests
{
    [Fact]
    public void Issue3107_RestartingOnHighDoesNotRepeatTheConsumedEntry()
    {
        using NodeHarness h = new();
        var document = Document([Node("up", "cond.compare", new { op = "gt", value = 100 })],
            [Wire("bars:close", "up:a"), Wire("up:out", "buy:trigger")]);
        IData[] bars = [h.Candle(1, 105), h.Candle(2, 105), h.Candle(3, 95), h.Candle(4, 105)];
        var uninterrupted = Run(document, bars);
        Assert.Equal(2, uninterrupted.Result.Fills.Count);
        var started = Run(document, bars[..1]);
        var state = (IDictionary<string, byte[]>)typeof(DocumentStrategy)
            .GetMethod("OnSave", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(started.Strategy, null)!;
        Assert.Single(started.Result.Fills);
        Assert.Empty(Run(document, bars[1..2], saved: state).Result.Fills);
        Assert.Single(Run(document, bars[1..], saved: state).Result.Fills);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    public void Issue3186_WarmupUsesOnlyBarsAvailableAtTheStart(int offset, int entries)
    {
        using NodeHarness h = new();
        var d = Document([Node("avg", "ind.sma", new { period = 2 }), Node("up", "cond.compare", new { op = "gt", value = 100 })],
            [Wire("bars:bars", "avg:bars"), Wire("avg:value", "up:a"), Wire("up:out", "buy:trigger")]);
        var live = h.Candle(3, 95);
        var prior = h.Candle(2, 120);
        var delayed = new Bar(prior.CandleSeries, prior.Open, prior.High, prior.Low, prior.Close, prior.Volume,
            prior.EventTime, live.CreatedTime.AddNanos(offset));
        var run = Run(d, [live], [h.Candle(1, 70), delayed]);
        Assert.Equal(entries, run.Result.Fills.Count);
    }
}

public sealed class HighPriorityActionTests
{
    private static void Reject(NodeHarness h, INodeEvaluator node, Order order)
    {
        var e = new OrderRejected(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, new AccountId("SIM-001"), "venue refusal", Guid.NewGuid(), default, default);
        order.Apply(e);
        h.Store.UpdateOrder(order);
        ((IOrderEventObserver)node).OnOrderEvent(e);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(50, false)]
    [InlineData(51, true)]
    public void Issue2996_PercentLossNeedsTheReportingCurrency(int free, bool allowed)
    {
        using NodeHarness h = new();
        var currency = free < 0 ? Currencies.BTC : Currencies.USDT;
        var balance = AccountBalance.Of(new Money(Math.Abs(free), currency), Money.Zero(currency));
        h.Store.AddAccount(new CashAccount(new AccountState(new AccountId("SIM-001"), AccountType.Cash, null, true,
            [balance], [], new Dictionary<string, string>(StringComparer.Ordinal), Guid.NewGuid(), default, default)));
        var gate = h.Create("risk.dailyLoss", new { unit = "percentOfBalance", limit = 2m });
        ((IStatefulNode)gate).LoadState(JsonSerializer.SerializeToElement(new { day = "1970-01-01", pnl = -1m }));
        Assert.Equal(allowed, h.Eval(gate, 1)["ok"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue2992_RepeatCloseWaitsForTerminalOutcome(bool reject)
    {
        using NodeHarness h = new();
        h.Open(3m, 100m);
        var node = h.Create("act.close");
        h.Eval(node, 1, new() { ["trigger"] = true });
        var close = Assert.Single(h.Orders);
        if (reject) { Reject(h, node, close); }
        else { h.Execute(node, close, 1, 100); }
        h.Eval(node, 2);
        h.Eval(node, 3, new() { ["trigger"] = true });
        Assert.Equal(reject ? 2 : 1, h.Orders.Count);
        if (!reject)
        {
            h.Execute(node, close, 2, 100);
            Assert.Equal(true, h.Eval(node, 4)["filled"]);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue3119_PostOnlyRefusalKeepsTheFilledGridLevelThroughRestart(bool immediate)
    {
        using NodeHarness h = new();
        var setup = new { levels = 2, sizePerLevel = 1m, profitPerGrid = 2m };
        var grid = h.Create("act.grid", setup);
        Dictionary<string, object?> inputs = new() { ["enable"] = true, ["from"] = 90m, ["to"] = 100m };
        h.Eval(grid, 1, inputs);
        h.Execute(grid, h.Orders[0], 1, 90);
        if (immediate) { h.OnSubmit = order => Reject(h, grid, order); }
        var state = h.Eval(grid, 2, inputs, h.Candle(2, 110));
        var refused = Assert.Single(h.Orders, o => o.IsSell);
        Assert.True(refused.IsPostOnly);
        if (!immediate) { Reject(h, grid, refused); }
        Assert.Equal(2m, state["levels"]);
        h.OnSubmit = null;
        grid = h.Restart(grid, "act.grid", setup);
        h.Eval(grid, 3, inputs);
        var exit = Assert.Single(h.Orders, o => o.IsSell && !o.IsClosed);
        Assert.True(exit.IsReduceOnly);
        Assert.Equal(1m, exit.Quantity.Value);
        h.Execute(grid, exit, 1, 92);
        Assert.Equal(1m, h.Eval(grid, 4, inputs)["roundTrips"]);
    }

    [Fact]
    public void Issue2902_OnlyTerminalTimeStopFailureAllowsAnotherAttempt()
    {
        using NodeHarness h = new();
        var p = h.Open(1, 100);
        var services = new Batch1NodeServices(h);
        var node = services.Create("risk.exit", new { timeStopBars = 1 });
        h.Eval(node, 1, new() { ["position"] = p.Id });
        h.Eval(node, 2);
        h.Eval(node, 3);
        var attempt = Assert.Single(services.Routed, v => v.Order.Type == OrderType.Market);
        Assert.Equal(p.Id, attempt.Position);
        Assert.True(attempt.Order.IsReduceOnly);
        Reject(h, node, attempt.Order);
        Assert.Contains(h.Decisions, d => d.Kind == "rejected");
        h.Eval(node, 4);
        h.Eval(node, 5);
        var attempts = services.Routed.Where(v => v.Order.Type == OrderType.Market).ToArray();
        Assert.Equal(2, attempts.Length);
        Assert.NotEqual(attempt.Order.ClientOrderId, attempts[1].Order.ClientOrderId);
        Assert.Equal(p.Id, attempts[1].Position);
    }

    [Fact]
    public void Issue3259_NoPositiveProtectiveTickRequestsOneClose()
    {
        using NodeHarness h = new();
        var p = h.Open(1m, .01m);
        var exit = h.Create("risk.exit", new { stop = new { anchor = "entry", offset = new { unit = "price", value = 2m } } });
        h.Eval(exit, 1, new() { ["position"] = p.Id });
        h.Eval(exit, 2);
        Assert.Empty(h.Orders);
        Assert.Equal(1, h.CloseRequests);
        Assert.Contains(h.Decisions, d => d.Kind == "exit");
    }

    [Fact]
    public void Issue3259_NonpositiveShortTargetAndTrailLeaveTheValidStopInPlace()
    {
        using NodeHarness h = new();
        h.OnSubmit = order => Batch1NodeServices.Accept(h, order);
        var p = h.Open(-1m, 100m);
        var exit = h.Create("risk.exit", new
        {
            target = new { unit = "percent", value = 150m },
            trail = new { to = "breakeven", afterR = 0m, value = 150m },
        });
        h.Eval(exit, 1, new() { ["position"] = p.Id });
        h.Eval(exit, 2, bar: h.Candle(2, 90m));
        Assert.True(Assert.Single(h.Orders).TriggerPrice?.Value > 100m);
        Assert.Empty(h.Modified);
        Assert.Equal(0, h.CloseRequests);
    }
}
