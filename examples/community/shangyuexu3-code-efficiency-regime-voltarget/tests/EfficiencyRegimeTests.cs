using Xunit;

namespace Shangyuexu3.EfficiencyRegime.Tests;

public sealed class EfficiencyRegimeTests
{
    [Fact]
    public void EfficiencyRatio_MonotonicTrend_ReturnsOne()
    {
        var er = new EfficiencyRatioIndicator(period: 4);
        decimal[] prices = [100m, 102m, 105m, 107m, 112m];

        for (int i = 0; i < prices.Length; i++)
        {
            er.UpdateRaw(prices[i]);
            if (i < 4)
            {
                Assert.False(er.IsInitialized);
            }
        }

        Assert.True(er.IsInitialized);
        Assert.Equal(1m, er.Value);
        Assert.Equal(12m, er.NetChange);
    }

    [Fact]
    public void EfficiencyRatio_RoundTripChop_ReturnsZero()
    {
        var er = new EfficiencyRatioIndicator(period: 4);
        decimal[] prices = [100m, 105m, 100m, 95m, 100m];

        foreach (decimal p in prices)
        {
            er.UpdateRaw(p);
        }

        Assert.True(er.IsInitialized);
        Assert.Equal(0m, er.Value);
        Assert.Equal(0m, er.NetChange);
    }

    [Fact]
    public void EfficiencyRatio_ExactHandComputedWindow_MatchesFormula()
    {
        var er = new EfficiencyRatioIndicator(period: 3);
        // Changes: +4, -2, +6 => path sum = 12, net = +8 => ER = 8/12 = 2/3
        decimal[] prices = [10m, 14m, 12m, 18m];
        foreach (decimal p in prices)
        {
            er.UpdateRaw(p);
        }

        Assert.True(er.IsInitialized);
        Assert.Equal(8m / 12m, er.Value);
        Assert.Equal(8m, er.NetChange);

        er.Reset();
        Assert.False(er.HasInputs);
        Assert.False(er.IsInitialized);
        Assert.Equal(0m, er.Value);
    }

    [Fact]
    public void DrawdownScale_LinearThrottleAndHardStop()
    {
        Assert.Equal(1m, RiskMath.ComputeDrawdownScale(1_000_000m, 1_010_000m, 1.5m, 5.0m, 0.35m));
        Assert.Equal(1m, RiskMath.ComputeDrawdownScale(1_000_000m, 990_000m, 1.5m, 5.0m, 0.35m));

        // Midpoint between 1.5% and 5.0% is 3.25% => scale = (1 + 0.35) / 2 = 0.675
        decimal mid = RiskMath.ComputeDrawdownScale(1_000_000m, 967_500m, 1.5m, 5.0m, 0.35m);
        Assert.Equal(0.675m, mid);

        // At or beyond hard stop (5%) => halted (0)
        Assert.Equal(0m, RiskMath.ComputeDrawdownScale(1_000_000m, 950_000m, 1.5m, 5.0m, 0.35m));
        Assert.Equal(0m, RiskMath.ComputeDrawdownScale(1_000_000m, 900_000m, 1.5m, 5.0m, 0.35m));
    }

    [Fact]
    public void OrderQuantity_RespectsBothRiskBudgetAndNotionalCap()
    {
        // Wide stop => risk budget binds: 1_000_000 * 1% / 5000 = 2.0 BTC (notional 100k < 200k cap)
        decimal riskBound = RiskMath.ComputeOrderQuantity(1_000_000m, 50_000m, 5_000m, 1m, 20m, 1m);
        Assert.Equal(2m, riskBound);

        // Tight stop => maxBalancePct cap binds: 1_000_000 * 20% / 50_000 = 4.0 BTC
        decimal capBound = RiskMath.ComputeOrderQuantity(1_000_000m, 50_000m, 100m, 1m, 20m, 1m);
        Assert.Equal(4m, capBound);

        // Drawdown throttle scales linearly
        decimal throttled = RiskMath.ComputeOrderQuantity(1_000_000m, 50_000m, 5_000m, 1m, 20m, 0.5m);
        Assert.Equal(1m, throttled);
    }
}
