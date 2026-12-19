using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Larry Williams' %R: -100 * (HH - close) / (HH - LL) over the last `period` bars (including the current bar).
// Warms up once `period` bars have been seen. A zero range (HH == LL) is reported as the -50 midpoint.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar   H   L   C    HH  LL   %R = -100 * (HH - C) / (HH - LL)
        // 1    10   8   9    (warming up)
        // 2    12   9  10    (warming up)
        // 3    11   8   9    12   8   -100 * (12 - 9) / (12 - 8) = -75
        // 4    14  10  14    14   8   -100 * (14 - 14) / (14 - 8) = 0
        // 5    13   7   7    14   7   -100 * (14 - 7) / (14 - 7) = -100
        // 6    12   8  10    14   7   -100 * (14 - 10) / (14 - 7) = -400 / 7
        WilliamsPercentR willr = new(3);

        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);
        Check.Close(-75m, willr.Value);

        willr.Update(Make.Bar(high: 14m, low: 10m, close: 14m));
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 13m, low: 7m, close: 7m));
        Assert.Equal(-100m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 8m, close: 10m));
        Check.Close(-400m / 7m, willr.Value);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(14)]
    public void Every_initialized_value_matches_a_from_scratch_reference_and_stochastic_identity(int period)
    {
        WilliamsPercentR willr = new(period);
        Stochastics stoch = new(period, 1);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            stoch.Update(Make.Bar(Series.Bars[i]));

            if (i + 1 < period)
            {
                Assert.False(willr.IsInitialized, $"index {i}");
                continue;
            }

            Assert.True(willr.IsInitialized, $"index {i}");

            decimal hh = decimal.MinValue;
            decimal ll = decimal.MaxValue;
            for (int j = i - period + 1; j <= i; j++)
            {
                if (Series.Bars[j].High > hh)
                {
                    hh = Series.Bars[j].High;
                }

                if (Series.Bars[j].Low < ll)
                {
                    ll = Series.Bars[j].Low;
                }
            }

            decimal range = hh - ll;
            decimal expected = range == 0m ? -50m : -100m * (hh - Series.Bars[i].Close) / range;

            Check.Close(expected, willr.Value, because: $"reference at index {i}");
            // By algebraic identity: %R = %K - 100.
            Check.Close(stoch.ValueK - 100m, willr.Value, 0.0000000001m, because: $"stochastic identity at index {i}");
        }
    }

    [Fact]
    public void A_zero_range_gives_the_negative_fifty_midpoint()
    {
        WilliamsPercentR willr = new(3);
        for (int i = 0; i < 3; i++)
        {
            willr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);
    }

    [Fact]
    public void Raw_values_are_treated_as_bars_with_high_low_and_close_equal()
    {
        WilliamsPercentR willr = new(3);
        foreach (decimal v in new[] { 10m, 20m, 15m })
        {
            willr.UpdateRaw(v);
        }

        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value); // -100 * (20 - 15) / (20 - 10)
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(period));
    }

    [Fact]
    public void Reset_forgets_old_extremes()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));

        willr.Reset();

        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 20m, low: 10m, close: 15m));
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 18m));
        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));

        Assert.True(willr.IsInitialized);
        Assert.Equal(0m, willr.Value); // would be ~ -98 if old 1000 high survived
    }
}
