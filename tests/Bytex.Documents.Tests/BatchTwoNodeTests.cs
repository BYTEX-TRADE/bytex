using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Annotations;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Examples.Nodes;

namespace Bytex.Documents.Tests;

public sealed class BatchTwoNodeTests
{
    [Fact]
    public void Issue3451_SessionOpensWithTheFirstCloseAfterTheStart()
    {
        using NodeHarness h = new();
        var session = h.Create("cond.time.session", new { start = "08:00", end = "16:00", bars = 2, phase = "open" });
        Assert.Equal(new object[] { false, true, true, false }, Enumerable.Range(480, 4).Select(m => h.Eval(session, m)["out"]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue3456_TheCurrentTickDeterminesSessionMembership(bool quote)
    {
        using NodeHarness h = new();
        var session = h.Create("cond.time.session", new { start = "08:00", end = "16:00" });
        var time = UnixNanos.FromSeconds(480 * 60);
        var q = new QuoteTick(h.Market.Id, h.Market.MakePrice(99m), h.Market.MakePrice(101m), h.Market.MakeQuantity(1), h.Market.MakeQuantity(1), time, time);
        var t = new TradeTick(h.Market.Id, h.Market.MakePrice(100), h.Market.MakeQuantity(1), AggressorSide.Buyer, new TradeId("trade"), time, time);
        Assert.Equal(false, h.Eval(session, 479)["out"]);
        Assert.Equal(true, h.Eval(session, 479, quote: quote ? q : null, trade: quote ? null : t)["out"]);
    }

    [Fact]
    public void Issue3501_AnAdoptedPositionDoesNotAgeDuringHistoryReplay()
    {
        using NodeHarness h = new();
        h.Open(1, 100);
        var node = h.Create("data.position");
        for (int i = 0; i < 10; i++) { h.Eval(node, i, warm: true); }
        Assert.Equal(0m, h.Eval(node, 10)["barsHeld"]);
        Assert.Equal(1m, h.Eval(node, 11)["barsHeld"]);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Issue5417_AnAdoptedLegCanChangeBeforeTheFirstFrame(int change)
    {
        using NodeHarness h = new();
        var p = h.Open(1, 100);
        var node = h.Create("data.position");
        h.Change(p, change, 110, node);
        var fields = h.Eval(node, 1);
        Assert.Equal(change > 0, fields["open"]);
        if (change > 0)
        {
            Assert.Equal(2m, fields["adds"]);
        }
        else
        {
            Assert.Equal(h.Market.MakePrice(110), fields.GetValueOrDefault("lastExitPrice"));
            Assert.Equal(0m, fields["lastExitBarsAgo"]);
        }
    }

    private static INodeEvaluator Restore(NodeHarness h, INodeEvaluator node, string type)
    {
        var restored = h.Create(type);
        if (node is IStatefulNode saved) { ((IStatefulNode)restored).LoadState(saved.SaveState()); }
        return restored;
    }

    [Fact]
    public void Issue3698_AReplayTailDoesNotReplaceOrDuplicateTheSession()
    {
        using NodeHarness h = new();
        var node = h.Create("level.vwapBands");
        for (int i = 1; i <= 5; i++) { ((IBarObserver)node).OnBar(h.Candle(i, 100 + i, i)); }
        var restored = Restore(h, node, "level.vwapBands");
        for (int i = 4; i <= 6; i++) { ((IBarObserver)restored).OnBar(h.Candle(i, 100 + i, i)); }
        ((IBarObserver)node).OnBar(h.Candle(6, 106, 6));
        var uninterrupted = h.Eval(node, 6);
        var resumed = h.Eval(restored, 6);
        foreach (string field in new[] { "vwap", "upper", "lower" }) { Assert.Equal(uninterrupted[field], resumed[field]); }
    }

    [Fact]
    public void Issue3799_MissingSwingLevelsRemainMissingAfterRecovery()
    {
        using NodeHarness h = new();
        var node = h.Create("level.swing");
        var state = JsonSerializer.SerializeToElement(new { bars = Array.Empty<Bar>(), high = (decimal?)null, low = (decimal?)null });
        var error = Record.Exception(() => ((IStatefulNode)node).LoadState(state));
        Assert.Null(error);
        ((IBarObserver)node).OnBar(h.Candle(1, 125));
        var fields = h.Eval(node, 1);
        Assert.DoesNotContain("high", fields.Keys);
        Assert.DoesNotContain("low", fields.Keys);
    }

    [Fact]
    public void Issue3819_LeavingAPhaseDiscardsItsScheduledPulses()
    {
        using NodeHarness h = new();
        var node = h.Create("flow.delay", new { bars = 2 });
        h.Eval(node, 1, new() { ["in"] = true });
        (node as IPhaseAware)?.OnPhaseExited();
        (node as IPhaseAware)?.OnPhaseEntered();
        Assert.Equal(false, h.Eval(node, 5)["out"]);
        h.Eval(node, 6, new() { ["in"] = true });
        Assert.Equal(true, h.Eval(node, 8)["out"]);
    }

    [Fact]
    public void Issue3951_OnceLatchWaitsForALiveSignal()
    {
        using NodeHarness h = new();
        var node = h.Create("cond.once");
        h.Eval(node, 1, new() { ["in"] = true }, warm: true);
        Assert.Equal(true, h.Eval(node, 2, new() { ["in"] = true })["out"]);
        Assert.Equal(false, h.Eval(node, 3, new() { ["in"] = true })["out"]);
    }

    // "Fire on the first bar" means the first bar the strategy can act on: warm-up history places no orders.
    [Theory]
    [InlineData(true, new[] { 1 })]
    [InlineData(false, new[] { 3 })]
    public void TimerCountsOnlyTheBarsAfterWarmup(bool fireImmediately, int[] expected)
    {
        using NodeHarness h = new();
        var node = h.Create("flow.timer", new { everyBars = 3, fireImmediately });
        for (int i = 1; i <= 4; i++)
        {
            var warm = h.Eval(node, i, warm: true);
            Assert.Equal(false, warm["tick"]);
            Assert.False(warm.ContainsKey("count"));
        }

        List<int> ticks = [];
        for (int live = 1; live <= 3; live++)
        {
            if (Equals(h.Eval(node, 4 + live)["tick"], true))
            {
                ticks.Add(live);
            }
        }

        Assert.Equal(expected, ticks);
    }

    [Fact]
    public void Issue4519_ScaleInImmediatelyAfterRestartKeepsInputLevels()
    {
        using NodeHarness h = new();
        var p = h.Open(1, 100);
        h.OnSubmit = order => Batch1NodeServices.Accept(h, order);
        var settings = new { anchor = "averageEntry", stop = new { anchor = "level", offset = new { unit = "price", value = 2 } }, target = new { unit = "level" } };
        string[] ports = ["position", "stopLevel", "targetLevel"];
        var node = h.Create("risk.exit", settings, ports);
        h.Eval(node, 1, new() { ["position"] = p.Id, ["stopLevel"] = 95m, ["targetLevel"] = 120m });
        Assert.Equal(2, h.Orders.Count);
        var restored = h.Restart(node, "risk.exit", settings, ports);
        h.Change(p, 1, 104, restored);
        var state = ((IStatefulNode)restored).SaveState();
        Assert.Equal(93m, state.GetProperty("stop").GetDecimal());
        Assert.Equal(120m, state.GetProperty("target").GetDecimal());
        Assert.Contains(h.Modified, change => change.Trigger?.Value == 93m && change.Quantity?.Value == 2m);
        Assert.Contains(h.Modified, change => change.Price?.Value == 120m && change.Quantity?.Value == 2m);
        Assert.Empty(h.Canceled);
    }

    [Theory]
    [InlineData("risk.noEntryNear", "ok", false)]
    [InlineData("event.proximity", "near", true)]
    public void Issue4812_InvertedIntervalsCannotHideTheStart(string type, string port, bool expected)
    {
        using NodeHarness h = new();
        var start = UnixNanos.FromSeconds(60 * 60);
        h.Annotations = [new Annotation(Guid.NewGuid(), start, start, UnixNanos.FromSeconds(10 * 60),
            [AnnotationScope.Global], "news", AnnotationSeverity.Critical, "Event", null, null, "fixture")];
        var node = h.Create(type, new { before = 1, after = 1 });
        Assert.Equal(expected, h.Eval(node, 60)[port]);
        Assert.Equal(!expected, h.Eval(node, 62)[port]);
    }

    [Fact]
    public void Issue5010_AFailedArithmeticFrameDoesNotPoisonTheNextOne()
    {
        using NodeHarness h = new();
        var node = h.Create("ind.math", new { op = "multiply", value = 2 });
        Assert.Null(Record.Exception(() =>
        {
            var fields = h.Eval(node, 1, new() { ["a"] = decimal.MaxValue });
            Assert.DoesNotContain("value", fields.Keys);
        }));
        Assert.Contains(h.Decisions, x => x.Kind == "math");
        Assert.Equal(8m, h.Eval(node, 2, new() { ["a"] = 4m })["value"]);
    }

    [Fact]
    public void Issue5380_MultipleTicksCannotAdvanceALossCooldown()
    {
        using NodeHarness h = new();
        var node = h.Create("risk.cooldown", new { bars = 2 });
        ((IPositionEventObserver)node).OnPositionEvent(h.CloseEvent());
        for (int n = 1; n <= 4; n++)
        {
            var time = UnixNanos.FromSeconds(60 + n);
            var tick = new TradeTick(h.Market.Id, h.Market.MakePrice(100), h.Market.MakeQuantity(1), AggressorSide.Buyer, new TradeId($"t{n}"), time, time);
            Assert.Equal(2m, h.Eval(node, 1, trade: tick)["barsLeft"]);
        }
        Assert.Equal(false, h.Eval(node, 2)["ok"]);
        Assert.Equal(false, h.Eval(node, 3)["ok"]);
        Assert.Equal(true, h.Eval(node, 4)["ok"]);
    }

    [Fact]
    public void Issue5401_AfterBarsWaitsForANewAnchorWhenReactivated()
    {
        using NodeHarness h = new();
        var node = h.Create("cond.time.afterBars", new { bars = 2 });
        h.Eval(node, 1, new() { ["since"] = true });
        (node as IPhaseAware)?.OnPhaseExited();
        (node as IPhaseAware)?.OnPhaseEntered();
        Assert.Equal(false, h.Eval(node, 10)["out"]);
        h.Eval(node, 11, new() { ["since"] = true });
        Assert.Equal(false, h.Eval(node, 12)["out"]);
        Assert.Equal(true, h.Eval(node, 13)["out"]);
    }

    [Fact]
    public void Issue5892_ExampleRangeUsesTheConnectedStream()
    {
        using NodeHarness h = new();
        var catalog = NodeCatalogComposer.Compose([new ExampleNodesPlugin()]);
        var node = h.Create("example.range", inputs: ["bars"], catalog: catalog);
        Bar primary = h.Candle(5, 100, open: 99);
        var slow = primary.CandleSeries with { Spec = primary.CandleSeries.Spec with { Step = 5 } };
        Bar secondary = h.Candle(5, 120, open: 96) with { CandleSeries = slow };
        Assert.Equal(0.2m, h.Eval(node, 5, new() { ["bars"] = secondary }, primary)["value"]);
    }

    [Fact]
    public void Issue6020_EngulfingUsesThePreviousCloseAcrossACheckpoint()
    {
        using NodeHarness h = new();
        var node = h.Create("cond.pattern.engulfing");
        ((IBarObserver)node).OnBar(h.Candle(1, 99m, open: 100m));
        var restored = Restore(h, node, "cond.pattern.engulfing");
        foreach (var target in new[] { node, restored })
        {
            ((IBarObserver)target).OnBar(h.Candle(2, 101m, open: 98m));
            Assert.Equal(true, h.Eval(target, 2)["out"]);
            ((IBarObserver)target).OnBar(h.Candle(3, 101m, open: 101m));
            Assert.Equal(false, h.Eval(target, 3)["out"]);
        }
    }
}
