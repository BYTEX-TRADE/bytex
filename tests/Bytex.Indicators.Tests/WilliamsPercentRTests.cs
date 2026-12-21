using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Larry Williams %R: (HH - close) / (HH - LL) * -100 over `period` bars, bounded in [-100, 0].
// A zero range (HH == LL) is reported as the -50 midpoint.
public class WilliamsPercentRTests
{
    private static decimal?[] NaiveWilliamsR(Ohlcv[] bars, int period)
    {
        decimal?[] result = new decimal?[bars.Length];
        for (int i = period - 1; i < bars.Length; i++)
        {
            decimal hh = bars[i].High;
            decimal ll = bars[i].Low;
            for (int j = i - period + 1; j <= i; j++)
            {
                if (bars[j].High > hh)
                {
                    hh = bars[j].High;
                }

                if (bars[j].Low < ll)
                {
                    ll = bars[j].Low;
                }
            }

            decimal range = hh - ll;
            result[i] = range == 0m ? -50m : (hh - bars[i].Close) / range * -100m;
        }

        return result;
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar   H   L   C    HH  LL   %R = (HH - C) / (HH - LL) * -100
        // 1    10   8   9    10   8   (10 - 9) / 2 * -100  = -50   (not initialized)
        // 2    12   9  11    12   8   (12 - 11) / 4 * -100 = -25   (not initialized)
        // 3    11   7   8    12   7   (12 - 8) / 5 * -100  = -80   (initialized)
        // 4    13  10  13    13   7   (13 - 13) / 6 * -100 = 0     (at high)
        // 5    12  10  10    13   7   (13 - 10) / 6 * -100 = -50   (midpoint)
        // 6    12   8   8    13   8   (13 - 8) / 5 * -100  = -100  (at low)
        WilliamsPercentR willr = new(3);

        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Check.Close(-50m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(willr.IsInitialized);
        Check.Close(-25m, willr.Value);

        willr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.True(willr.IsInitialized);
        Check.Close(-80m, willr.Value);

        willr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Check.Close(-50m, willr.Value);

        willr.Update(Make.Bar(high: 12m, low: 8m, close: 8m));
        Check.Close(-100m, willr.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(21)]
    public void From_the_first_textbook_value_on_it_matches_the_independent_naive_reference(int period)
    {
        decimal?[] expected = NaiveWilliamsR(Series.Bars, period);
        WilliamsPercentR willr = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            if (expected[i] is { } value)
            {
                Assert.True(willr.IsInitialized, $"expected initialized at index {i}");
                Check.Close(value, willr.Value, because: $"period {period}, index {i}");
                Assert.InRange(willr.Value, -100m, 0m);
            }
            else
            {
                Assert.False(willr.IsInitialized, $"expected not initialized at index {i}");
            }
        }
    }

    [Theory]
    [InlineData(5)]
    [InlineData(14)]
    public void Satisfies_the_exact_identity_with_fast_stochastic_percent_K(int period)
    {
        WilliamsPercentR willr = new(period);
        Stochastics stoch = new(period, 1);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            var bar = Make.Bar(Series.Bars[i]);
            willr.Update(bar);
            stoch.Update(bar);
            if (willr.IsInitialized)
            {
                Check.Close(stoch.ValueK - 100m, willr.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void Flat_zero_range_window_reports_the_negative_fifty_midpoint()
    {
        WilliamsPercentR willr = new(3);
        for (int i = 0; i < 4; i++)
        {
            willr.Update(100m, 100m, 100m);
        }

        Assert.True(willr.IsInitialized);
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void UpdateRaw_treats_scalar_input_as_high_low_and_close()
    {
        WilliamsPercentR willr = new(3);
        willr.UpdateRaw(10m);
        Check.Close(-50m, willr.Value);
        willr.UpdateRaw(20m);
        Check.Close(0m, willr.Value);
        willr.UpdateRaw(15m);
        Assert.True(willr.IsInitialized);
        Check.Close(-50m, willr.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-14)]
    public void Rejects_non_positive_period(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(period));
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        WilliamsPercentR willr = new(5);
        decimal[] firstRun = new decimal[Series.Bars.Length];
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            firstRun[i] = willr.Value;
        }

        willr.Reset();
        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(firstRun[i], willr.Value);
        }
    }
}
