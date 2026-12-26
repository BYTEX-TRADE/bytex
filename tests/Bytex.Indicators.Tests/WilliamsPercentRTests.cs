using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R (Williams, 1979): -100 * (HH - close) / (HH - LL) over the last
// period bars, current bar included. 0 is a close at the period high, -100 a
// close at the period low. A flat window (HH == LL) reads -50, the midpoint,
// matching the Stochastics flat-window convention. The first textbook value
// needs a full window, so IsInitialized rises on bar `period`.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar   H   L   C    HH  LL   %R
        // 1     10  8   9    -   -    warm-up
        // 2     12  9   10   -   -    warm-up
        // 3     11  8   9    12  8    -100 * (12 - 9) / (12 - 8) = -75
        // 4     12  10  12   12  8    close at the highest high  = 0
        // 5     11  9   9    12  8    -100 * (12 - 9) / (12 - 8) = -75
        // 6     11  9   9    12  9    close at the lowest low    = -100
        WilliamsPercentR willr = new(3);

        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(willr.HasInputs);
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);
        Check.Close(-75m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 10m, close: 12m));
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 9m, close: 9m));
        Check.Close(-75m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 9m, close: 9m));
        Check.Close(-100m, willr.Value);
    }

    [Fact]
    public void A_flat_window_reads_the_midpoint()
    {
        WilliamsPercentR willr = new(3);
        for (int i = 0; i < 3; i++)
        {
            willr.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        }

        Assert.True(willr.IsInitialized);
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void Period_one_reads_where_the_close_sits_in_its_own_bar()
    {
        WilliamsPercentR willr = new(1);

        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);
        Check.Close(-50m, willr.Value);

        willr.Update(Make.Bar(high: 10m, low: 8m, close: 10m));
        Check.Close(0m, willr.Value);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(14)]
    [InlineData(25)]
    public void From_the_first_full_window_on_it_matches_the_naive_reference(int period)
    {
        WilliamsPercentR willr = new(period);
        Ohlcv[] bars = Series.Bars;

        for (int i = 0; i < bars.Length; i++)
        {
            willr.Update(Make.Bar(bars[i]));
            if (i + 1 < period)
            {
                Assert.False(willr.IsInitialized, $"index {i}");
                continue;
            }

            // Independent from-scratch evaluation over the same window.
            decimal highest = decimal.MinValue;
            decimal lowest = decimal.MaxValue;
            for (int j = i - period + 1; j <= i; j++)
            {
                highest = Math.Max(highest, bars[j].High);
                lowest = Math.Min(lowest, bars[j].Low);
            }

            decimal range = highest - lowest;
            decimal expected = range == 0m ? -50m : -100m * (highest - bars[i].Close) / range;
            Assert.True(willr.IsInitialized, $"index {i}");
            Check.Close(expected, willr.Value, because: $"index {i}");
            Assert.InRange(willr.Value, -100m, 0m);
        }
    }

    [Fact]
    public void It_is_the_stochastic_percent_K_shifted_by_one_hundred()
    {
        // Same window, same extremes: %R = %K - 100 by construction, so the two
        // implementations cross-check each other on every bar.
        WilliamsPercentR willr = new(14);
        Stochastics stoch = new(14, 1);

        foreach (Ohlcv bar in Series.Bars)
        {
            willr.Update(Make.Bar(bar));
            stoch.Update(Make.Bar(bar));
            if (willr.IsInitialized)
            {
                Check.Close(stoch.ValueK - 100m, willr.Value);
            }
        }
    }

    [Fact]
    public void Reset_clears_the_window_and_the_value()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Check.Close(-75m, willr.Value);

        willr.Reset();
        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Check.Close(0m, willr.Value);

        // The pre-reset extremes must not leak into the next window.
        willr.Update(Make.Bar(high: 5m, low: 4m, close: 4.5m));
        willr.Update(Make.Bar(high: 5m, low: 4m, close: 4.5m));
        willr.Update(Make.Bar(high: 5m, low: 4m, close: 5m));
        Check.Close(0m, willr.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_refused(int period) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(period));
}
