using Xunit;

namespace RegimeGuardedTrend.Tests;

public sealed class RegimeGuardTests
{
    private static readonly GuardParameters Parameters = new(
        MinTrendSeparation: 0.0012m,
        MinAtrFraction: 0.0003m,
        MaxAtrFraction: 0.0035m,
        CooldownBars: 60,
        StopAtrMultiple: 2m,
        TrailingAtrMultiple: 2.5m);

    // A bar that passes every entry guard: close 50,000 above the slow EMA,
    // fast 0.18% above slow, slow rising, ATR 0.12% of price, cooldown past.
    private static GuardInput Qualifying() => new(
        Close: 50_000m,
        FastEma: 50_080m,
        SlowEma: 49_990m,
        SlowEmaSlope: 25m,
        Atr: 60m,
        IsLong: false,
        EntryPrice: 0m,
        PeakClose: 0m,
        BarsSinceExit: 500);

    [Fact]
    public void Qualifying_regime_enters()
    {
        (GuardDecision decision, _) = RegimeGuard.Evaluate(Qualifying(), Parameters);
        Assert.Equal(GuardDecision.Enter, decision);
    }

    [Fact]
    public void Touching_emas_do_not_enter_however_fresh_the_cross()
    {
        // Fast above slow, but by 0.02% of price: the bundled example buys
        // here; the round-trip fee alone is 0.20%.
        GuardInput input = Qualifying() with { FastEma = 50_000m };
        (GuardDecision decision, string reason) = RegimeGuard.Evaluate(input, Parameters);
        Assert.Equal(GuardDecision.Wait, decision);
        Assert.Contains("separation", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Cooldown_blocks_reentry_after_an_exit()
    {
        GuardInput input = Qualifying() with { BarsSinceExit = 59 };
        (GuardDecision decision, _) = RegimeGuard.Evaluate(input, Parameters);
        Assert.Equal(GuardDecision.Wait, decision);
    }

    [Fact]
    public void Falling_slow_ema_blocks_entry()
    {
        GuardInput input = Qualifying() with { SlowEmaSlope = -1m };
        (GuardDecision decision, _) = RegimeGuard.Evaluate(input, Parameters);
        Assert.Equal(GuardDecision.Wait, decision);
    }

    [Theory]
    [InlineData(10)] // ATR 0.02% of price: too quiet to pay the fee.
    [InlineData(200)] // ATR 0.40% of price: too disorderly to size safely.
    public void Volatility_outside_the_band_blocks_entry(decimal atr)
    {
        GuardInput input = Qualifying() with { Atr = atr };
        (GuardDecision decision, _) = RegimeGuard.Evaluate(input, Parameters);
        Assert.Equal(GuardDecision.Wait, decision);
    }

    [Fact]
    public void Hard_stop_exits_before_the_opposite_cross()
    {
        // Entry 50,000, ATR 60, stop multiple 2: the stop is 49,880 while
        // the fast EMA is still above the slow one.
        GuardInput input = Qualifying() with
        {
            IsLong = true,
            Close = 49_880m,
            EntryPrice = 50_000m,
            PeakClose = 50_000m,
        };
        (GuardDecision decision, string reason) = RegimeGuard.Evaluate(input, Parameters);
        Assert.Equal(GuardDecision.Exit, decision);
        Assert.Contains("hard", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Trailing_stop_exits_from_the_peak_close()
    {
        // Peak 51,000, ATR 60, trailing multiple 2.5: exit at 50,850 even
        // though the trade is still in profit and the trend has not crossed.
        GuardInput input = Qualifying() with
        {
            IsLong = true,
            Close = 50_850m,
            FastEma = 50_900m,
            SlowEma = 50_700m,
            EntryPrice = 50_000m,
            PeakClose = 51_000m,
        };
        (GuardDecision decision, string reason) = RegimeGuard.Evaluate(input, Parameters);
        Assert.Equal(GuardDecision.Exit, decision);
        Assert.Contains("trailing", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Intact_trend_holds()
    {
        GuardInput input = Qualifying() with
        {
            IsLong = true,
            EntryPrice = 49_900m,
            PeakClose = 50_000m,
        };
        (GuardDecision decision, _) = RegimeGuard.Evaluate(input, Parameters);
        Assert.Equal(GuardDecision.Hold, decision);
    }

    [Fact]
    public void Sizing_risks_the_budget_at_the_stop_and_never_exceeds_the_cap()
    {
        // 50 USDT risked over a 2 x 60 stop buys 0.4166...; a tiny ATR
        // would buy more, so the 0.5 cap binds instead.
        Assert.Equal(50m / 120m, RegimeGuard.SizeFromRisk(50m, 60m, 2m, 0.5m));
        Assert.Equal(0.5m, RegimeGuard.SizeFromRisk(50m, 10m, 2m, 0.5m));
        Assert.Equal(0m, RegimeGuard.SizeFromRisk(0m, 60m, 2m, 0.5m));
    }
}
