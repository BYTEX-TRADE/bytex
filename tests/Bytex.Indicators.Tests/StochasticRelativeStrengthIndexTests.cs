using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Stochastic RSI: raw = (RSI - min RSI) / (max RSI - min RSI) * 100 over the range
// period, %K = SMA(k) of raw, %D = SMA(d) of %K. Only initialized RSI values enter
// the range window. A flat RSI window reads as the 50 midpoint, like Stochastics.
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // rsi = 2, range = 3, k = 2, d = 2. Prices alternate 10, 11, 10, 11, ...
        // Wilder RSI(2) by hand (seed sums, then gain/loss decay by half each step):
        //   price 10 (3rd): gains 1, losses 1            -> RSI 50
        //   price 11 (4th): gain sum 1.5, loss sum 0.5   -> RSI 75
        //   price 10 (5th): gain sum 0.75, loss sum 1.25 -> RSI 37.5
        //   price 11 (6th): gain 1.375, loss 0.625       -> RSI 68.75
        //   price 10 (7th): gain 0.6875, loss 1.3125     -> RSI 34.375
        // Raw over the last 3 RSI values:
        //   5th: (37.5 - 37.5) / (75 - 37.5)       = 0
        //   6th: (68.75 - 37.5) / (75 - 37.5)      = 83.333...
        //   7th: (34.375 - 34.375) / (68.75 - 34.375) = 0
        // %K = SMA(2) of raw: 6th (0 + 83.333)/2 = 41.666..., 7th (83.333 + 0)/2 = 41.666...
        // %D = SMA(2) of %K:  7th (41.666... + 41.666...)/2 = 41.666...
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3, kPeriod: 2, dPeriod: 2);
        foreach (decimal price in new[] { 10m, 11m, 10m, 11m })
        {
            stochRsi.UpdateRaw(price);
        }

        Assert.False(stochRsi.IsInitialized);

        stochRsi.UpdateRaw(10m);
        Check.Close(37.5m, stochRsi.Rsi);
        Assert.False(stochRsi.IsInitialized);

        stochRsi.UpdateRaw(11m);
        Check.Close(68.75m, stochRsi.Rsi);
        Check.Close(125m / 3m, stochRsi.ValueK);
        Assert.False(stochRsi.IsInitialized);

        stochRsi.UpdateRaw(10m);
        Check.Close(34.375m, stochRsi.Rsi);
        Check.Close(125m / 3m, stochRsi.ValueK);
        Check.Close(125m / 3m, stochRsi.ValueD);
        Assert.True(stochRsi.IsInitialized);
    }

    [Fact]
    public void A_constant_series_pins_rsi_and_reads_as_the_midpoint()
    {
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3, kPeriod: 2, dPeriod: 2);
        for (int i = 0; i < 10; i++)
        {
            stochRsi.UpdateRaw(100m);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(50m, stochRsi.ValueK);
        Assert.Equal(50m, stochRsi.ValueD);
    }

    [Fact]
    public void A_one_directional_series_pins_rsi_at_an_extreme_and_reads_as_the_midpoint()
    {
        StochasticRelativeStrengthIndex rising = new(rsiPeriod: 2, rangePeriod: 3, kPeriod: 1, dPeriod: 1);
        StochasticRelativeStrengthIndex falling = new(rsiPeriod: 2, rangePeriod: 3, kPeriod: 1, dPeriod: 1);
        for (int i = 0; i < 8; i++)
        {
            rising.UpdateRaw(100m + i);
            falling.UpdateRaw(100m - i);
        }

        Assert.Equal(100m, rising.Rsi);
        Assert.Equal(50m, rising.ValueK);
        Assert.Equal(0m, falling.Rsi);
        Assert.Equal(50m, falling.ValueK);
    }

    [Fact]
    public void Rsi_at_the_window_high_gives_100_and_at_the_low_gives_0()
    {
        // rsi = 1 tracks the last move only: up -> 100, down -> 0.
        // range = 2, k = d = 1, so %K is the raw value.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 1, rangePeriod: 2, kPeriod: 1, dPeriod: 1);
        stochRsi.UpdateRaw(10m);
        stochRsi.UpdateRaw(9m); // RSI 0, window [0]
        stochRsi.UpdateRaw(10m); // RSI 100, window [0, 100] -> raw 100
        Assert.Equal(100m, stochRsi.ValueK);
        Assert.Equal(100m, stochRsi.ValueD);

        stochRsi.UpdateRaw(9m); // RSI 0, window [100, 0] -> raw 0
        Assert.Equal(0m, stochRsi.ValueK);
        Assert.Equal(0m, stochRsi.ValueD);
    }

    [Fact]
    public void It_is_not_initialized_until_the_first_textbook_percent_D()
    {
        // Defaults need 14 + 14 + 3 + 3 - 2 = 32 prices.
        StochasticRelativeStrengthIndex stochRsi = new();
        for (int i = 1; i <= 31; i++)
        {
            stochRsi.UpdateRaw(100m + (i % 5));
            Assert.False(stochRsi.IsInitialized, $"after {i} prices");
        }

        stochRsi.UpdateRaw(103m);
        Assert.True(stochRsi.IsInitialized);
    }

    [Theory]
    [InlineData(0, 14, 3, 3)]
    [InlineData(14, 0, 3, 3)]
    [InlineData(14, 14, 0, 3)]
    [InlineData(14, 14, 3, 0)]
    [InlineData(-1, 14, 3, 3)]
    public void A_period_below_one_is_rejected(int rsiPeriod, int rangePeriod, int kPeriod, int dPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new StochasticRelativeStrengthIndex(rsiPeriod, rangePeriod, kPeriod, dPeriod));
    }

    [Fact]
    public void Reset_forgets_the_rsi_and_both_smoothing_windows()
    {
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 1, rangePeriod: 2, kPeriod: 1, dPeriod: 1);
        stochRsi.UpdateRaw(10m);
        stochRsi.UpdateRaw(11m);
        stochRsi.UpdateRaw(12m);
        Assert.True(stochRsi.IsInitialized);

        stochRsi.Reset();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.ValueK);
        Assert.Equal(0m, stochRsi.ValueD);
        Assert.Equal(0m, stochRsi.Rsi);

        stochRsi.UpdateRaw(50m);
        stochRsi.UpdateRaw(49m);
        Assert.False(stochRsi.IsInitialized);
    }

    [Fact]
    public void Very_large_prices_do_not_overflow_the_bounded_rsi_window()
    {
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, rangePeriod: 3, kPeriod: 1, dPeriod: 1);
        decimal step = 1000000000000000000000000000m; // 1e27
        foreach (decimal price in new[] { step, 2m * step, step, 2m * step, step, 2m * step, step })
        {
            stochRsi.UpdateRaw(price);
        }

        Assert.True(stochRsi.IsInitialized);
        Assert.InRange(stochRsi.ValueK, 0m, 100m);
        Assert.InRange(stochRsi.ValueD, 0m, 100m);
    }
}
