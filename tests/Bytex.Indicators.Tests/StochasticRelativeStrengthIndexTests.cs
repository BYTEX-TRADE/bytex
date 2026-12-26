namespace Bytex.Indicators.Tests;

// Stochastic RSI expected values computed independently (Python reference implementing
// Wilder RSI + stochastic-of-RSI, kept with the PR description), not from this code.
// Hand case: RSI period 2, prices 10 11 10 12 11 -> RSI 50, 83.333.., 50.
// Stochastic period 3 over [50, 83.333.., 50] -> (50-50)/(83.333..-50) = 0.
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void Hand_computed_case()
    {
        StochasticRelativeStrengthIndex s = new(rsiPeriod: 2, stochasticPeriod: 3, smoothK: 1, smoothD: 1);
        foreach (decimal p in new[] { 10m, 11m, 10m, 12m, 11m })
        {
            s.UpdateRaw(p);
        }

        Assert.True(s.IsInitialized);
        Assert.Equal(0m, s.Raw);
        Assert.Equal(0m, s.K);
        Assert.Equal(0m, s.D);
    }

    [Fact]
    public void Flat_rsi_window_reports_zero()
    {
        // Monotonic rise pins RSI at 100; flat window is the documented 0/0 convention.
        StochasticRelativeStrengthIndex s = new();
        for (int i = 1; i <= 60; i++)
        {
            s.UpdateRaw(i);
        }

        Assert.True(s.IsInitialized);
        Assert.Equal(0m, s.Raw);
    }

    [Fact]
    public void Values_stay_in_range_and_reset_clears_state()
    {
        StochasticRelativeStrengthIndex s = new();
        for (int i = 0; i < 200; i++)
        {
            s.UpdateRaw(100m + (decimal)(10 * Math.Sin(i / 3.0)));
            Assert.InRange(s.Raw, 0m, 100m);
            Assert.InRange(s.K, 0m, 100m);
            Assert.InRange(s.D, 0m, 100m);
        }

        s.Reset();
        Assert.False(s.IsInitialized);
        Assert.False(s.HasInputs);
        Assert.Equal(0m, s.Raw);
    }

    [Theory]
    [InlineData(0, 14, 3, 3)]
    [InlineData(14, 0, 3, 3)]
    [InlineData(14, 14, 0, 3)]
    [InlineData(14, 14, 3, 0)]
    public void Invalid_periods_throw(int rsi, int stoch, int k, int d)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(rsi, stoch, k, d));
    }
}
