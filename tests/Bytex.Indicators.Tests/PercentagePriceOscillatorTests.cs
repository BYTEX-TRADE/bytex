using Bytex.Core.Model;

namespace Bytex.Indicators.Tests;

public class PercentagePriceOscillatorTests
{
    [Fact]
    public void Matches_exact_ema_percentage_spread_and_signal_line()
    {
        // Fast=2 (alpha=2/3), Slow=3 (alpha=1/2), Signal=2 (alpha=2/3)
        PercentagePriceOscillator ppo = new(fastPeriod: 2, slowPeriod: 3, signalPeriod: 2);
        ExponentialMovingAverage fast = new(2);
        ExponentialMovingAverage slow = new(3);
        ExponentialMovingAverage signal = new(2);

        decimal[] prices = [100m, 110m, 120m, 108m, 115m, 130m];
        for (int i = 0; i < prices.Length; i++)
        {
            ppo.UpdateRaw(prices[i]);
            fast.UpdateRaw(prices[i]);
            slow.UpdateRaw(prices[i]);
            decimal expectedPpo = ((fast.Value - slow.Value) / slow.Value) * 100m;
            signal.UpdateRaw(expectedPpo);

            Assert.Equal(expectedPpo, ppo.Value, 12);
            Assert.Equal(signal.Value, ppo.Signal, 12);
            Assert.Equal(expectedPpo - signal.Value, ppo.Histogram, 12);
            Assert.Equal(i >= 2, ppo.IsInitialized);
        }
    }

    [Fact]
    public void Is_scale_invariant_unlike_macd()
    {
        PercentagePriceOscillator ppoA = new(3, 6, 2);
        PercentagePriceOscillator ppoB = new(3, 6, 2);
        decimal[] basePrices = [100m, 102m, 105m, 101m, 108m, 112m, 110m, 116m];

        foreach (decimal p in basePrices)
        {
            ppoA.UpdateRaw(p);
            ppoB.UpdateRaw(p * 1000m);
        }

        Assert.True(ppoA.IsInitialized);
        Assert.Equal(ppoA.Value, ppoB.Value, 12);
        Assert.Equal(ppoA.Signal, ppoB.Signal, 12);
        Assert.Equal(ppoA.Histogram, ppoB.Histogram, 12);
    }

    [Fact]
    public void Constant_price_produces_zero_ppo_signal_and_histogram()
    {
        PercentagePriceOscillator ppo = new(2, 4, 2);
        for (int i = 0; i < 6; i++)
        {
            ppo.UpdateRaw(50m);
        }

        Assert.True(ppo.IsInitialized);
        Assert.Equal(0m, ppo.Value);
        Assert.Equal(0m, ppo.Signal);
        Assert.Equal(0m, ppo.Histogram);
    }

    [Fact]
    public void Reset_clears_state_and_reproduces_identical_output()
    {
        PercentagePriceOscillator ppo = new(2, 3, 2);
        decimal[] prices = [100m, 110m, 120m, 108m, 115m];

        foreach (decimal p in prices) ppo.UpdateRaw(p);
        decimal v = ppo.Value, s = ppo.Signal, h = ppo.Histogram;

        ppo.Reset();
        Assert.False(ppo.HasInputs);
        Assert.False(ppo.IsInitialized);
        Assert.Equal(0m, ppo.Value);
        Assert.Equal(0m, ppo.Signal);
        Assert.Equal(0m, ppo.Histogram);

        foreach (decimal p in prices) ppo.UpdateRaw(p);
        Assert.Equal(v, ppo.Value);
        Assert.Equal(s, ppo.Signal);
        Assert.Equal(h, ppo.Histogram);
    }

    [Theory]
    [InlineData(0, 26, 9)]
    [InlineData(12, 0, 9)]
    [InlineData(12, 26, 0)]
    public void Rejects_non_positive_periods(int fast, int slow, int signal)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PercentagePriceOscillator(fast, slow, signal));
    }

    [Fact]
    public void Factory_creates_ppo_with_custom_parameters_and_price_type()
    {
        BuiltinIndicatorFactory factory = new();
        PercentagePriceOscillator ppo = Assert.IsType<PercentagePriceOscillator>(
            factory.Create("PPO", new Dictionary<string, string>
            {
                ["fast"] = "5",
                ["slow"] = "15",
                ["signal"] = "4",
                ["priceType"] = "Bid",
            }));

        Assert.Equal("PPO(5,15,4)", ppo.Name);
        Assert.Equal(5, ppo.FastPeriod);
        Assert.Equal(15, ppo.SlowPeriod);
        Assert.Equal(4, ppo.SignalPeriod);
        Assert.Equal(PriceType.Bid, ppo.PriceType);
    }
}
