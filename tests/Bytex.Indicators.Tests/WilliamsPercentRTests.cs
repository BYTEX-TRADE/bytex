using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Williams %R: -100 * (HH - close) / (HH - LL) over the last `period` bars including the current bar.
// Warm-up completes on bar `period`. A flat window (HH == LL) reads -50.
public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3
        // bar  H   L   C    HH  LL  %R
        // 1    10  8   9    10  8   (warming up)
        // 2    12  9   10   12  8   (warming up)
        // 3    11  8   9    12  8   -100 * (12 - 9) / (12 - 8) = -75
        // 4    14  10  14   14  8   -100 * (14 - 14) / (14 - 8) = 0
        // 5    13  6   6    14  6   -100 * (14 - 6) / (14 - 6) = -100
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(willr.HasInputs);
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 12m, low: 9m, close: 10m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 11m, low: 8m, close: 9m));
        Assert.True(willr.IsInitialized);
        Check.Close(-75m, willr.Value);

        willr.Update(Make.Bar(high: 14m, low: 10m, close: 14m));
        Check.Close(0m, willr.Value);

        willr.Update(Make.Bar(high: 13m, low: 6m, close: 6m));
        Check.Close(-100m, willr.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(14)]
    public void From_the_first_textbook_value_on_it_matches_the_naive_reference(int period)
    {
        decimal?[] expected = Reference.WilliamsPercentR(Series.Bars, period);
        WilliamsPercentR willr = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            willr.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(expected[i].HasValue, willr.IsInitialized);
            if (expected[i] is { } value)
            {
                Check.Close(value, willr.Value, because: $"period {period}, index {i}");
            }
        }
    }

    [Fact]
    public void It_equals_fast_stochastic_K_minus_100_on_every_bar()
    {
        WilliamsPercentR willr = new(14);
        Stochastics stoch = new(14, 1);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            Bytex.Core.Model.Data.Bar bar = Make.Bar(Series.Bars[i]);
            willr.Update(bar);
            stoch.Update(bar);
            Assert.Equal(stoch.IsInitialized, willr.IsInitialized);
            Check.Close(stoch.ValueK - 100m, willr.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void A_zero_range_gives_the_midpoint_instead_of_dividing_by_zero()
    {
        WilliamsPercentR willr = new(3);
        for (int i = 0; i < 4; i++)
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
        Check.Close(-50m, willr.Value); // -100 * (20 - 15) / (20 - 10)
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(period));
    }

    [Fact]
    public void Reset_forgets_old_extremes_and_warm_up_state()
    {
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        willr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));

        willr.Reset();

        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        willr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));
        Assert.True(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value); // would be -98.1 if the old 1..1000 range had survived
    }
}
