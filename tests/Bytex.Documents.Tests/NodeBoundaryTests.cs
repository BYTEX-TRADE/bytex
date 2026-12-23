using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Documents.Annotations;
using Bytex.Documents.Runtime;

namespace Bytex.Documents.Tests;

public class NodeBoundaryTests
{
    [Fact]
    public void Restart_preserves_delayed_pulses_and_elapsed_bars()
    {
        using NodeHarness h = new();
        var p = new { bars = 3 };
        INodeEvaluator delay = h.Create("flow.delay", p);
        h.Eval(delay, 1, new() { ["in"] = true });
        h.Eval(delay, 2, new() { ["in"] = true });
        delay = h.Restart(delay, "flow.delay", p);
        Assert.Equal(false, h.Eval(delay, 3)["out"]);
        Assert.Equal(true, h.Eval(delay, 4)["out"]);
        Assert.Equal(true, h.Eval(delay, 5)["out"]);
        Assert.Equal(false, h.Eval(delay, 6)["out"]);
    }

    [Fact]
    public void Restart_preserves_after_bars_anchor()
    {
        using NodeHarness h = new();
        var p = new { bars = 3 };
        INodeEvaluator node = h.Create("cond.time.afterBars", p);
        h.Eval(node, 20, new() { ["since"] = true });
        node = h.Restart(node, "cond.time.afterBars", p);
        Assert.Equal(false, h.Eval(node, 22)["out"]);
        Assert.Equal(true, h.Eval(node, 23)["out"]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cooldown_restores_pending_and_active_loss(bool pending)
    {
        using NodeHarness h = new();
        var p = new { bars = 3 };
        INodeEvaluator node = h.Create("risk.cooldown", p);
        ((IPositionEventObserver)node).OnPositionEvent(h.CloseEvent());
        if (!pending)
        {
            h.Eval(node, 4);
        }

        node = h.Restart(node, "risk.cooldown", p);
        Assert.Equal(pending ? 3m : 2m, h.Eval(node, 5)["barsLeft"]);
        Assert.Equal(true, h.Eval(node, pending ? 8 : 7)["ok"]);
    }

    [Fact]
    public void Counter_preserves_the_previous_boolean_level()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("flow.counter");
        h.Eval(node, 3, new() { ["increment"] = true });
        node = h.Restart(node, "flow.counter");
        Assert.Equal(1m, h.Eval(node, 4, new() { ["increment"] = true })["count"]);
        h.Eval(node, 5, new() { ["increment"] = false });
        Assert.Equal(2m, h.Eval(node, 6, new() { ["increment"] = true })["count"]);
    }

    [Fact]
    public void Hold_continues_across_restart_but_restarts_after_a_phase_gap()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("cond.holdFor");
        for (int i = 1; i <= 2; i++)
        {
            h.Eval(node, i, new() { ["in"] = true });
        }

        node = h.Restart(node, "cond.holdFor");
        Assert.Equal(true, h.Eval(node, 3, new() { ["in"] = true })["out"]);
        Assert.IsAssignableFrom<IPhaseAware>(node).OnPhaseExited();
        ((IPhaseAware)node).OnPhaseEntered();
        Assert.Equal(1m, h.Eval(node, 8, new() { ["in"] = true })["count"]);
    }

    [Fact]
    public void A_phase_gap_breaks_a_hold_even_if_reentry_is_true()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("cond.holdFor");
        h.Eval(node, 1, new() { ["in"] = true });
        h.Eval(node, 2, new() { ["in"] = true });
        (node as IPhaseAware)?.OnPhaseExited();
        (node as IPhaseAware)?.OnPhaseEntered();
        Assert.Equal(false, h.Eval(node, 6, new() { ["in"] = true })["out"]);
    }

    [Fact]
    public void Cross_retains_previous_sign_at_restart()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("cond.cross");
        h.Eval(node, 2, new() { ["value"] = 1m, ["reference"] = 2m });
        node = h.Restart(node, "cond.cross");
        Assert.Equal(true, h.Eval(node, 3, new() { ["value"] = 3m, ["reference"] = 2m })["out"]);
    }

    [Fact]
    public void Equality_is_still_not_above_on_the_next_tick()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("cond.cross");
        h.Eval(node, 2, new() { ["value"] = 3m, ["reference"] = 2m });
        h.Eval(node, 3, new() { ["value"] = 2m, ["reference"] = 2m });
        Assert.Equal(false, h.Eval(node, 3, trade: Trade(h, 4))["above"]);
    }

    [Fact]
    public void Timer_counts_the_first_closed_bar()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("flow.timer", new { everyBars = 3 });
        Assert.Equal(new[] { false, false, true, false, false, true },
            Enumerable.Range(0, 6).Select(i => (bool)h.Eval(node, i)["tick"]!));
    }

    [Fact]
    public void Opening_and_closing_windows_contain_exactly_the_requested_bars()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("cond.time.session", new { start = "08:00", end = "16:00", bars = 2, phase = "close" });
        Assert.Equal(false, h.Eval(node, 958)["out"]);
        Assert.Equal(true, h.Eval(node, 959)["out"]);
        Assert.Equal(true, h.Eval(node, 960)["out"]);
        Assert.Equal(false, h.Eval(node, 961)["out"]);
    }

    [Fact]
    public void Open_window_is_measured_from_session_start_even_when_inactive()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("cond.time.session", new { start = "08:00", end = "16:00", bars = 2, phase = "open" });
        Assert.Equal(true, h.Eval(node, 480)["out"]);
        Assert.Equal(false, h.Eval(node, 600)["out"]);
        Assert.Equal(true, h.Eval(node, 480 + 1440)["out"]);
    }

    [Fact]
    public void Zero_baseline_has_no_percentage_slope()
    {
        using NodeHarness h = new();
        INodeEvaluator slope = h.Create("ind.slope", new { lookback = 1, percent = true });
        h.Eval(slope, 0, new() { ["value"] = 0m });
        Assert.Equal(0m, h.Eval(slope, 1, new() { ["value"] = 5m })["value"]);
    }

    [Fact]
    public void Negative_reference_preserves_the_sign_of_a_percentage_gap()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("ind.distance");
        Assert.Equal(25m, h.Eval(node, 1, new() { ["value"] = -3m, ["reference"] = -4m })["value"]);
    }

    [Fact]
    public void Round_floor_never_moves_above_an_input_just_short_of_the_step()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("level.round", new { step = 5m });
        decimal x = 5m - 1e-28m;
        Assert.Equal(0m, h.Eval(node, 1, new() { ["price"] = x })["below"]);
        Assert.Equal(-5m, h.Eval(node, 2, new() { ["price"] = -1m })["below"]);
    }

    [Fact]
    public void The_midpoint_is_a_measurement_before_order_rounding()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("data.price");
        var quote = new QuoteTick(h.Market.Id, h.Market.MakePrice(100.01m), h.Market.MakePrice(100.02m),
            h.Market.MakeQuantity(1), h.Market.MakeQuantity(1), default, default);
        Assert.Equal(100.015m, h.Eval(node, 1, quote: quote)["value"]);
    }

    private static TradeTick Trade(NodeHarness h, int minute)
    {
        UnixNanos time = UnixNanos.FromSeconds(minute * 60L);
        return new TradeTick(h.Market.Id, h.Market.MakePrice(2m), h.Market.MakeQuantity(1), AggressorSide.Buyer, new TradeId("T"), time, time);
    }

    [Theory]
    [InlineData("risk.noEntryNear", "ok", false)]
    [InlineData("event.proximity", "near", true)]
    [InlineData("event.active", "active", true)]
    [InlineData("cond.time.window", "out", true)]
    public void Time_decisions_use_the_triggering_tick(string type, string output, bool expected)
    {
        using NodeHarness h = new();
        UnixNanos start = UnixNanos.FromSeconds(8 * 3600);
        h.Annotations = [new Annotation(Guid.NewGuid(), start, start, start.AddNanos(UnixNanos.NanosPerHour),
            [AnnotationScope.Global], "news", AnnotationSeverity.Critical, "Event", null, null, "fixture")];
        INodeEvaluator node = h.Create(type);
        Assert.Equal(expected, h.Eval(node, 420, trade: Trade(h, 481))[output]);
    }

    [Fact]
    public void Funding_horizon_uses_tick_time()
    {
        using NodeHarness h = new();
        h.Store.AddFundingRate(new FundingRateUpdate(h.Market.Id, 0.0001m, UnixNanos.FromSeconds(7200), default, default));
        Assert.Equal(1m, h.Eval(h.Create("data.funding"), 0, trade: Trade(h, 60))["hoursToNext"]);
    }

    private static void Observe(INodeEvaluator node, params Bar[] bars)
    {
        foreach (Bar bar in bars)
        {
            ((IBarObserver)node).OnBar(bar);
        }
    }

    [Fact]
    public void Engulfing_requires_both_edges_of_the_previous_body()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("cond.pattern.engulfing");
        Observe(node, h.Candle(0, 99m, open: 100m), h.Candle(1, 101m, open: 98m));
        Assert.Equal(true, h.Eval(node, 1)["out"]);
    }

    [Theory]
    [InlineData("level.session", "sessionStart")]
    [InlineData("level.swing", "newHigh")]
    public void Unconsumed_level_pulses_expire_on_the_next_bar(string type, string output)
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create(type, new { strength = 1 });
        Observe(node, h.Candle(1, 5m), h.Candle(2, 8m), h.Candle(3, 5m), h.Candle(4, 6m));
        Assert.Equal(false, h.Eval(node, 4)[output]);
    }

    [Theory]
    [InlineData("level.session", "barsInSession", 3)]
    [InlineData("level.swing", "high", 8)]
    [InlineData("level.prevBar", "close", 8)]
    public void Level_state_continues_across_restart(string type, string output, int expected)
    {
        using NodeHarness h = new();
        var p = new { strength = 1 };
        INodeEvaluator node = h.Create(type, p);
        Observe(node, h.Candle(1, 5m), h.Candle(2, 8m));
        node = h.Restart(node, type, p);
        Observe(node, h.Candle(3, 5m));
        Assert.Equal((decimal)expected, h.Eval(node, 3)[output]);
    }

    [Theory]
    [InlineData("level.session", "barsInSession", 2)]
    [InlineData("level.vwapBands", "vwap", 7)]
    public void A_midnight_close_is_in_the_session_that_just_finished(string type, string output, int expected)
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create(type);
        Observe(node, h.Candle(1439, 6m), h.Candle(1440, 8m));
        Assert.Equal((decimal)expected, h.Eval(node, 1440)[output]);
    }

    [Fact]
    public void Day_rollover_clears_vwap_deviations()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("level.vwapBands");
        Observe(node, h.Candle(1438, 100m), h.Candle(1439, 120m), h.Candle(1441, 111m));
        Assert.Equal(false, h.Eval(node, 1441)["ready"]);
    }

    [Fact]
    public void Bands_measure_distance_from_vwap()
    {
        using NodeHarness h = new();
        INodeEvaluator node = h.Create("level.vwapBands", new { period = 2 });
        Observe(node, h.Candle(1, 100m, 1000m), h.Candle(2, 110m), h.Candle(3, 110m));
        var values = h.Eval(node, 3);
        decimal width = (decimal)values["upper"]! - (decimal)values["vwap"]!;
        decimal a = 10000m / 1001, b = 10000m / 1002;
        Assert.Equal((a * a + b * b) / 2m, width * width, 16);
    }

    [Fact]
    public void Tick_frames_do_not_advance_bar_rolling_windows_in_slope_zscore_or_divergence()
    {
        using NodeHarness h = new();
        QuoteTick quote = new(h.Market.Id, h.Market.MakePrice(100m), h.Market.MakePrice(101m),
            h.Market.MakeQuantity(1m), h.Market.MakeQuantity(1m), UnixNanos.FromSeconds(70), UnixNanos.FromSeconds(70));

        INodeEvaluator slope = h.Create("ind.slope", new { lookback = 2 });
        INodeEvaluator zscore = h.Create("ind.zscore", new { period = 3 });
        INodeEvaluator divergence = h.Create("cond.pattern.divergence", new { type = "bullish", lookback = 2 });

        // One bar close is not enough to warm up any of the three nodes.
        Assert.Equal(false, h.Eval(slope, 0, new() { ["value"] = 100m })["ready"]);
        Assert.Equal(false, h.Eval(zscore, 0, new() { ["value"] = 100m })["ready"]);
        Assert.Equal(false, h.Eval(divergence, 0, new() { ["price"] = 100m, ["oscillator"] = 40m })["out"]);

        // Intra-bar quotes within bar 0 must not fill or overwrite bar-based rolling windows.
        for (int i = 0; i < 4; i++)
        {
            Assert.Equal(false, h.Eval(slope, 0, new() { ["value"] = 100m + i }, quote: quote)["ready"]);
            Assert.Equal(false, h.Eval(zscore, 0, new() { ["value"] = 100m + i }, quote: quote)["ready"]);
            Assert.Equal(false, h.Eval(divergence, 0, new() { ["price"] = 90m - i, ["oscillator"] = 60m + i }, quote: quote)["out"]);
        }

        // Complete bar 1 and bar 2 on bar closes; now slope (lookback 2 -> 3 bars) and zscore (period 3 -> 3 bars) warm up cleanly.
        Assert.Equal(false, h.Eval(slope, 1, new() { ["value"] = 102m })["ready"]);
        var slopeAt2 = h.Eval(slope, 2, new() { ["value"] = 104m });
        Assert.Equal(true, slopeAt2["ready"]);
        Assert.Equal(2m, (decimal)slopeAt2["value"]!);

        Assert.Equal(false, h.Eval(zscore, 1, new() { ["value"] = 102m })["ready"]);
        var zAt2 = h.Eval(zscore, 2, new() { ["value"] = 104m });
        Assert.Equal(true, zAt2["ready"]);
        decimal expectedZ = (decimal)zAt2["value"]!;

        // Quotes inside bar 2 must leave the bar-close slope and zscore unchanged.
        var slopeOnQuote = h.Eval(slope, 2, new() { ["value"] = 200m }, quote: quote);
        var zOnQuote = h.Eval(zscore, 2, new() { ["value"] = 200m }, quote: quote);
        Assert.Equal(true, slopeOnQuote["ready"]);
        Assert.Equal(2m, (decimal)slopeOnQuote["value"]!);
        Assert.Equal(true, zOnQuote["ready"]);
        Assert.Equal(expectedZ, (decimal)zOnQuote["value"]!);

        // Divergence sees bar 1 (95, 35), then on bar 2 (90, 45) price makes a lower low while oscillator is higher -> true.
        Assert.Equal(false, h.Eval(divergence, 1, new() { ["price"] = 95m, ["oscillator"] = 35m })["out"]);
        Assert.Equal(true, h.Eval(divergence, 2, new() { ["price"] = 90m, ["oscillator"] = 45m })["out"]);
    }
}
