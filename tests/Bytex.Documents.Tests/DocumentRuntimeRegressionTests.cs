using System.Reflection;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Catalog;
using Bytex.Documents.Runtime;
using Bytex.Documents.Schema;
using Bytex.Documents.Validation;

namespace Bytex.Documents.Tests;

public partial class DocumentFrameTests
{
    [Fact]
    public void Issue2425_A_zero_pinned_reference_blocks_the_document_before_evaluation()
    {
        StrategyDocument WithLevel(decimal price) => Document(
            [Node("level", "level.pinned", new { price }), Node("x", "cond.cross")],
            [Wire("bars:close", "x:value"), Wire("level:price", "x:reference"), Wire("x:out", "buy:trigger")]);
        var validator = new DocumentValidator();
        Assert.Contains(validator.Validate(WithLevel(0m)).Blocks, x => x.NodeId == "level");
        var valid = WithLevel(100m);
        Assert.Empty(validator.Validate(valid).Blocks);
        using NodeHarness h = new();
        var run = Run(valid, [h.Candle(1, 99m), h.Candle(2, 101m)]);
        Assert.Equal(true, run.Strategy.LastValues["x:out"]);
        Assert.Single(run.Result.Fills);
    }

    [Fact]
    public void Issue2434_Cross_requires_fresh_observations_in_each_activation()
    {
        using NodeHarness h = new();
        var node = h.Create("cond.cross");
        object? Above(int index, decimal price) =>
            h.Eval(node, index, new() { ["value"] = price, ["reference"] = 100m })["out"];
        Assert.Equal(false, Above(1, 99m));
        (node as IPhaseAware)?.OnPhaseExited();
        (node as IPhaseAware)?.OnPhaseEntered();
        Assert.Equal(false, Above(3, 101m));
        Assert.Equal(false, Above(4, 99m));
        Assert.Equal(true, Above(5, 101m));
    }

    [Theory]
    [InlineData("Saturday, sunday")]
    [InlineData("sat, SUN")]
    public void Issue2689_Weekday_names_and_abbreviations_select_the_same_window(string days)
    {
        using NodeHarness h = new();
        var window = h.Create("cond.time.window", new { days });
        // Unix epoch starts on Thursday. Evaluate each day at 10:00 UTC.
        Assert.Equal(false, h.Eval(window, 600)["out"]);
        Assert.Equal(true, h.Eval(window, 2 * 1440 + 600)["out"]);
        Assert.Equal(true, h.Eval(window, 3 * 1440 + 600)["out"]);
        Assert.Equal(false, h.Eval(window, 4 * 1440 + 600)["out"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Issue2974_An_exit_and_two_entries_between_frames_belong_to_different_trades(bool restore)
    {
        using NodeHarness h = new();
        var node = h.Create("data.position");
        var old = h.Open(1m, 100m, node);
        h.Eval(node, 0);
        h.Change(old, -1m, 110m, node);
        var next = h.Open(1m, 105m, node, minute: 2);
        h.Change(next, 1m, 106m, node, minute: 3);
        if (restore) { node = h.Restart(node, "data.position"); }
        var values = h.Eval(node, 4);
        Assert.Equal(h.Market.MakePrice(110m), values["lastExitPrice"]);
        Assert.Equal(2m, values["adds"]);
        h.Change(next, -1m, 108m, node, minute: 5);
        Assert.Equal(2m, h.Eval(node, 5)["adds"]);
    }

    [Fact]
    public void Issue3209_Disabled_pulses_cannot_drive_a_transition()
    {
        var baseline = Pulses();
        var d = baseline with
        {
            Nodes = [.. baseline.Nodes, Node("trigger", "flow.timer")],
            Phases = [new PhaseDef { Id = "entry", Initial = true, Nodes = ["trigger"] }, new PhaseDef { Id = "again" }],
            Transitions = [new TransitionDef { From = "entry", To = "again", On = "trigger:tick" }],
        };
        var disabled = d with { Nodes = d.Nodes.Select(n => n.Id == "trigger" ? n with { Disabled = true } : n).ToList() };
        var validator = new DocumentValidator();
        Assert.Contains(validator.Validate(disabled).Blocks, x => x.Code == Codes.TransitionInvalid);
        Assert.DoesNotContain(validator.Validate(d).Blocks, x => x.Code == Codes.TransitionInvalid);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Issue3243_Timer_preserves_its_cadence_through_checkpoint(bool immediate)
    {
        using NodeHarness h = new();
        var settings = new { everyBars = 3, fireImmediately = immediate };
        var timer = h.Create("flow.timer", settings);
        var control = h.Create("flow.timer", settings);
        for (int i = 1; i <= 8; i++)
        {
            if (i == (immediate ? 4 : 3)) { timer = h.Restart(timer, "flow.timer", settings); }
            var expected = h.Eval(control, i);
            var actual = h.Eval(timer, i);
            Assert.Equal(expected["tick"], actual["tick"]);
            Assert.Equal(expected["count"], actual["count"]);
        }
    }

    [Fact]
    public void Issue3244_Channel_depends_on_spread_even_above_decimal_square_range()
    {
        using NodeHarness h = new();
        decimal[] Fit(decimal baseline, decimal span)
        {
            var node = h.Create("level.channel", new { lookback = 3, k = 1m });
            var observer = Assert.IsAssignableFrom<IBarObserver>(node);
            observer.OnBar(h.Candle(1, baseline));
            observer.OnBar(h.Candle(2, baseline + 3m * span));
            observer.OnBar(h.Candle(3, baseline));
            var values = h.Eval(node, 3);
            return new[] { "mid", "upper", "lower", "slope" }.Select(k => Assert.IsType<decimal>(values[k])).ToArray();
        }
        var normal = Fit(100m, 1m);
        var shifted = Fit(1e28m, 1m);
        Assert.Equal(1e28m + 1m, shifted[0]);
        Assert.Equal(1e28m + 2m, shifted[1]);
        Assert.Equal(1e28m, shifted[2]);
        Assert.Equal(0m, shifted[3]);
        Assert.Equal(5e28m + 1m, Fit(5e28m, 1m)[0]);
        Assert.Equal(101m, normal[0]);
        Assert.Equal(101m + 1.414213562373095m, normal[1], 12);
        Assert.Equal(101m - 1.414213562373095m, normal[2], 12);
        var wide = Fit(1e17m, 1e15m);
        for (int i = 0; i < 4; i++) { Assert.Equal(normal[i], wide[i] / 1e15m, 10); }
    }

    [Fact]
    public void Issue3268_Tick_bursts_schedule_one_delay_pulse_per_due_bar()
    {
        using NodeHarness h = new();
        var node = h.Create("flow.delay", new { bars = 2 });
        for (int i = 0; i < 1000; i++)
        {
            UnixNanos time = new(i + 1);
            var trade = new TradeTick(h.Market.Id, h.Market.MakePrice(100), h.Market.MakeQuantity(1), AggressorSide.Buyer,
                new TradeId($"t{i}"), time, time);
            Assert.Equal(false, h.Eval(node, 5, new() { ["in"] = true }, trade: trade)["out"]);
        }
        var state = Assert.IsAssignableFrom<IStatefulNode>(node).SaveState();
        Assert.Equal(1, state.GetArrayLength());
        node = h.Restart(node, "flow.delay", new { bars = 2 });
        Assert.Equal(false, h.Eval(node, 6)["out"]);
        Assert.Equal(true, h.Eval(node, 7)["out"]);
        Assert.Equal(false, h.Eval(node, 7)["out"]);
        Assert.Equal(false, h.Eval(node, 8)["out"]);
    }

    [Fact]
    public void Issue3283_A_denial_is_reported_once_if_the_next_frame_occurs_after_restart()
    {
        using NodeHarness h = new();
        var action = h.Create("act.order");
        h.Eval(action, 0, new() { ["trigger"] = true, ["quantity"] = 1m });
        var order = Assert.Single(h.Orders);
        var denial = new OrderDenied(order.ModuleHostId, order.StrategyId, order.MarketKey,
            order.ClientOrderId, "budget too low", Guid.NewGuid(), default, default);
        order.Apply(denial);
        h.Store.UpdateOrder(order);
        Assert.IsAssignableFrom<IOrderEventObserver>(action).OnOrderEvent(denial);
        action = h.Restart(action, "act.order");
        Assert.Equal(true, h.Eval(action, 1)["rejected"]);
        Assert.Equal(false, h.Eval(action, 2)["rejected"]);
    }

    [Fact]
    public void Issue3138_Each_volume_bar_from_a_single_trade_advances_the_rolling_window()
    {
        using NodeHarness h = new();
        var document = Rolling() with
        {
            CandleSeriesDefinitions = [Sample.CandleSeriesDefinitions[0] with { Aggregation = "volume", Step = 1, Source = "computed" }],
        };
        var time = UnixNanos.FromSeconds(60);
        var trade = new TradeTick(h.Market.Id, h.Market.MakePrice(100), h.Market.MakeQuantity(3),
            AggressorSide.Buyer, new TradeId("block"), time, time);
        var (_, strategy) = Run(document, [trade]);
        Assert.Equal(3, Assert.Single(strategy.Warmup).Received);
        Assert.Equal(3, strategy.BarFrames);
        Assert.Equal(2, strategy.LastFrame!.Index);
        Assert.Equal(3m, strategy.LastValues["hold:count"]);
        Assert.Equal(true, strategy.LastValues["slope:ready"]);
        Assert.Equal(0m, strategy.LastValues["slope:value"]);
    }

    [Fact]
    public void Issue3138_A_warmup_boundary_is_not_a_new_volume_close()
    {
        using var engine = Engine();
        using NodeHarness h = new();
        var doc = Rolling() with
        {
            CandleSeriesDefinitions = [Sample.CandleSeriesDefinitions[0] with { Aggregation = "volume", Step = 1, Source = "computed" }],
        };
        var series = DocumentValidator.ToCandleSeries(doc.CandleSeriesDefinitions[0], h.Market.Id);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = doc });
        engine.AddStrategy(strategy);
        strategy.Start();
        try
        {
            var process = typeof(DocumentStrategy).GetMethod("ProcessBar", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var close = h.Candle(1, 100m) with { CandleSeries = series };
            process.Invoke(strategy, [close, true]);
            process.Invoke(strategy, [close, false]);
            Assert.Equal(1, strategy.BarFrames);
            var next = h.Candle(2, 102m) with { CandleSeries = series };
            process.Invoke(strategy, [next, false]);
            process.Invoke(strategy, [next, false]);
            Assert.Equal(3, strategy.BarFrames);
            Assert.Equal(3m, strategy.LastValues["hold:count"]);
        }
        finally
        {
            strategy.Stop();
        }
    }

    [Fact]
    public void Issue3211_Reactivating_a_slow_slope_reuses_its_last_sample_until_the_next_close()
    {
        using var engine = Engine();
        using NodeHarness h = new();
        var doc = Rolling() with
        {
            CandleSeriesDefinitions = [Sample.CandleSeriesDefinitions[0], Sample.CandleSeriesDefinitions[0] with { Ref = "slow", Step = 5 }],
            Nodes = Rolling().Nodes.Select(n => n.Id == "bars" ? Node("bars", "data.bars", new { candleSeries = "slow" }) : n).ToList(),
            Phases = [new PhaseDef { Id = "active", Initial = true, Nodes = ["slope"] }, new PhaseDef { Id = "idle" }],
        };
        var series = DocumentValidator.ToCandleSeries(doc.CandleSeriesDefinitions[1], h.Market.Id);
        DocumentStrategy strategy = new(new DocumentStrategyConfig { Document = doc });
        engine.AddStrategy(strategy);
        strategy.Start();
        void Invoke(string name, params object?[] args) =>
            typeof(DocumentStrategy).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(strategy, args);
        void Pair(int minute)
        {
            Invoke("ProcessBar", h.Candle(minute, 100 + minute) with { CandleSeries = series }, false);
            Invoke("ProcessBar", h.Candle(minute, 120), false);
        }
        try
        {
            Pair(5);
            Pair(10);
            Pair(15);
            Assert.Equal(5m, strategy.LastValues["slope:value"]);
            Invoke("EnterPhase", "idle", false);
            Invoke("ProcessBar", h.Candle(16, 120), false);
            Assert.False(strategy.LastValues.ContainsKey("slope:value"));
            Invoke("EnterPhase", "active", false);
            Invoke("ProcessBar", h.Candle(17, 120), false);
            Assert.Equal(5m, strategy.LastValues["slope:value"]);
            Pair(20);
            Assert.Equal(5m, strategy.LastValues["slope:value"]);
        }
        finally
        {
            strategy.Stop();
        }
    }

    [Fact]
    public void Issue3234_Snapshots_show_the_effective_enum_and_text_settings()
    {
        using NodeHarness h = new();
        IReadOnlyList<ConditionSnapshot> Describe(bool refs)
        {
            object Value(string key, string literal) => refs ? new Dictionary<string, string> { ["$param"] = key } : literal;
            var document = Document(
                [Node("when", "cond.time.window", new { days = Value("day", "thu") }),
                 Node("test", "cond.compare", new { op = Value("operator", "gt"), value = 10m })],
                [Wire("bars:close", "test:a"), Wire("test:out", "buy:trigger")]) with
            {
                Parameters = [
                    new ParameterDef { Name = "day", Type = "string", Value = "thu" },
                    new ParameterDef { Name = "operator", Type = "enum", Value = "gt", Choices = ["lt", "gt"] },
                ],
            };
            return Run(document, [h.Candle(600, 100m)]).Strategy.LastFrame!.Conditions;
        }
        var literal = Describe(false);
        var resolved = Describe(true);
        foreach (var (node, key) in new[] { ("when", "days"), ("test", "op") })
        {
            var expected = Assert.Single(literal, x => x.NodeId == node);
            var actual = Assert.Single(resolved, x => x.NodeId == node);
            Assert.Equal(expected.Output, actual.Output);
            Assert.Equal(expected.Params[key], actual.Params[key]);
        }
    }
}
