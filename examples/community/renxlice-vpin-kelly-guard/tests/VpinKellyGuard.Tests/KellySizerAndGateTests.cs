using Renxlice.VpinKellyGuard;

namespace VpinKellyGuard.Tests;

public sealed class KellySizerAndGateTests
{
    [Fact]
    public void DecimalMath_Sqrt_matches_exact_and_irrational_reference_values()
    {
        Assert.Equal(0m, DecimalMath.Sqrt(0m));
        Assert.Equal(1m, DecimalMath.Sqrt(1m));
        Assert.Equal(12m, DecimalMath.Sqrt(144m));
        Assert.Equal(0.5m, DecimalMath.Sqrt(0.25m));

        decimal sqrt2 = DecimalMath.Sqrt(2m);
        Assert.True(Math.Abs(sqrt2 - 1.4142135623730950488016887242m) < 0.00000000000000000001m);
        Assert.Throws<ArgumentOutOfRangeException>(() => DecimalMath.Sqrt(-1m));
    }

    [Fact]
    public void CostEdgeGate_enforces_exact_bps_hurdle()
    {
        // 22 bps round-trip * 2.5 ratio = 55 bps minimum required excursion.
        CostEdgeGate gate = new(roundTripCostBps: 22m, minEdgeToCostRatio: 2.5m);
        Assert.Equal(55m, gate.RequiredEdgeBps);

        // 50 bps move (10000 -> 10050) must be blocked.
        Assert.False(gate.AllowsEntry(entryPrice: 10_000m, targetPrice: 10_050m));
        // 55 bps exact move (10000 -> 10055) must pass.
        Assert.True(gate.AllowsEntry(entryPrice: 10_000m, targetPrice: 10_055m));
        Assert.Equal(2L, gate.EvaluatedCount);
        Assert.Equal(1L, gate.BlockedCount);
    }

    [Fact]
    public void KellySizer_cold_start_and_bayesian_update_match_hand_calculation()
    {
        DrawdownConstrainedKellySizer sizer = new(
            windowTrades: 20,
            kellyFraction: 0.25m,
            minRiskFraction: 0.0025m,
            maxRiskFraction: 0.0200m,
            priorWinRate: 0.50m,
            priorPayoffRatio: 1.25m,
            priorWeight: 10m);

        // Cold start: p = 0.50, b = 1.25 => f* = 0.50 - 0.50 / 1.25 = 0.10.
        Assert.Equal(0.10m, sizer.ComputeFullKelly());

        // Add 6 wins of +200 and 4 losses of -100:
        // posterior p = (10*0.5 + 6) / (10 + 10) = 11/20 = 0.55
        // empirical b = 200 / 100 = 2.0; empWeight = min(6, 4) = 4
        // posterior b = (10*1.25 + 4*2.0) / 14 = 20.5 / 14
        for (int i = 0; i < 6; i++)
        {
            sizer.RecordClosedTrade(200m);
        }

        for (int i = 0; i < 4; i++)
        {
            sizer.RecordClosedTrade(-100m);
        }

        decimal expectedB = (12.5m + 8.0m) / 14m;
        decimal expectedFullKelly = 0.55m - (0.45m / expectedB);
        Assert.True(Math.Abs(sizer.ComputeFullKelly() - expectedFullKelly) < 0.000000000001m);
    }

    [Fact]
    public void Drawdown_throttle_cooldown_and_hard_halt_operate_deterministically()
    {
        DrawdownConstrainedKellySizer sizer = new(
            drawdownThrottleCap: 0.08m,
            drawdownMinScale: 0.25m,
            hardMaxDrawdown: 0.15m,
            maxConsecutiveLosses: 2,
            cooldownBars: 3);

        sizer.UpdateEquity(100_000m);
        Assert.Equal(1.0m, sizer.ComputeDrawdownScale());

        // 4% drawdown = halfway to 8% cap => scale = 1 - 0.5 * (1 - 0.25) = 0.625.
        sizer.UpdateEquity(96_000m);
        Assert.Equal(0.04m, sizer.CurrentDrawdown);
        Assert.Equal(0.625m, sizer.ComputeDrawdownScale());

        // Two consecutive losses trigger a 3-bar cooldown.
        sizer.RecordClosedTrade(-100m);
        Assert.Equal(0, sizer.CooldownBarsRemaining);
        sizer.RecordClosedTrade(-100m);
        Assert.Equal(3, sizer.CooldownBarsRemaining);
        Assert.Equal(0m, sizer.ComputeEffectiveRiskFraction(enableKelly: true, enableDrawdownGovernor: true, fixedRiskFraction: 0.01m));

        // Cooldown expires after 3 bar ticks.
        sizer.OnBarTick();
        sizer.OnBarTick();
        sizer.OnBarTick();
        Assert.Equal(0, sizer.CooldownBarsRemaining);
        Assert.True(sizer.ComputeEffectiveRiskFraction(enableKelly: true, enableDrawdownGovernor: true, fixedRiskFraction: 0.01m) > 0m);

        // Hard 15% drawdown halts all further risk-taking.
        sizer.UpdateEquity(84_000m);
        Assert.True(sizer.IsHaltedByDrawdown);
        Assert.Equal(0m, sizer.ComputeEffectiveRiskFraction(enableKelly: true, enableDrawdownGovernor: true, fixedRiskFraction: 0.01m));
    }
}
