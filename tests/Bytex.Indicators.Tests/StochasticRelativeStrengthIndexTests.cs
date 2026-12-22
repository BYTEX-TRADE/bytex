using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void The_first_two_readings_match_a_hand_computed_Wilder_table()
    {
        // Seed with changes +2, -2. Each subsequent average halves the old average and adds half the new gain or loss.
        // Close     Average gain     Average loss     RSI = 100 * gain / (gain + loss)
        //    10          1                1             50
        //    14          5/2              1/2          250/3
        //    12          5/4              5/4           50
        //    13          9/8              5/8          450/7
        StochasticRelativeStrengthIndex indicator = new(2, 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            indicator.UpdateRaw(close);
            Assert.True(indicator.HasInputs);
            Assert.False(indicator.IsInitialized);
            Assert.Equal(0m, indicator.Value);
        }

        indicator.UpdateRaw(12m);
        Assert.True(indicator.IsInitialized);
        Assert.Equal(0m, indicator.Value);

        indicator.UpdateRaw(13m);
        Check.Close(300m / 7m, indicator.Value); // 100 * (450/7 - 50) / (250/3 - 50)
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(2, 3)]
    [InlineData(5, 1)]
    [InlineData(3, 7)]
    [InlineData(14, 14)]
    public void Each_bar_matches_a_fresh_window_of_independently_computed_RSI_values(int rsiPeriod, int rangePeriod)
    {
        decimal?[] rsi = Reference.RsiWilder(Series.Closes, rsiPeriod);
        StochasticRelativeStrengthIndex indicator = new(rsiPeriod, rangePeriod);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            indicator.Update(Make.Bar(Series.Bars[i]));
            int start = i + 1 - rangePeriod;
            Assert.Equal(start >= rsiPeriod, indicator.IsInitialized);
            if (start < rsiPeriod)
            {
                Assert.Equal(0m, indicator.Value);
                continue;
            }

            decimal[] window = rsi[start..(i + 1)].Select(v => v!.Value).ToArray();
            decimal low = window.Min();
            decimal high = window.Max();
            decimal expected = high == low ? 50m : (window[^1] - low) / (high - low) * 100m;
            Check.Close(expected, indicator.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void Expiring_the_low_can_flatten_a_window_before_the_next_move()
    {
        // For the first six closes, the four initialized readings are 50, 250/3, 250/3, 250/3.
        // The oldest low expires on the sixth close, leaving three equal readings.
        StochasticRelativeStrengthIndex indicator = new(2, 3);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 14m })
        {
            indicator.UpdateRaw(close);
        }

        Assert.True(indicator.IsInitialized);
        Assert.Equal(100m, indicator.Value);
        indicator.UpdateRaw(14m);
        Assert.Equal(50m, indicator.Value);

        // Wilder gain/loss pairs become (5/16, 9/16) then (21/32, 9/32).
        // With RSI values [250/3, 250/7, 70], the last reading is 72% up the range.
        indicator.UpdateRaw(13m);
        Assert.Equal(0m, indicator.Value);
        indicator.UpdateRaw(14m);
        Check.Close(72m, indicator.Value);
    }

    [Theory]
    [InlineData(1, -1, 0)]
    [InlineData(-1, 1, 100)]
    [InlineData(0, 0, 50)]
    public void A_flat_RSI_range_reads_50_even_when_prices_trend(int step, int nextStep, int expected)
    {
        StochasticRelativeStrengthIndex indicator = new(2, 3);
        for (int i = 0; i < 5; i++)
        {
            indicator.UpdateRaw(10m + i * step);
        }

        Assert.True(indicator.IsInitialized);
        Assert.Equal(50m, indicator.Value);
        indicator.UpdateRaw(10m + 4 * step + nextStep);
        Assert.Equal((decimal)expected, indicator.Value);
    }

    [Fact]
    public void A_tiny_but_nonzero_RSI_range_still_has_two_endpoints()
    {
        // Wilder is seeded at 50. A small uptick is a new high, then its reversal is a new low.
        StochasticRelativeStrengthIndex indicator = new(2, 2);
        foreach (decimal close in new[] { 10m, 12m, 10m, 10.000000000000000001m })
        {
            indicator.UpdateRaw(close);
        }

        Assert.Equal(100m, indicator.Value);
        indicator.UpdateRaw(10m);
        Assert.Equal(0m, indicator.Value);
    }

    [Theory]
    [InlineData(2)] // Wilder seed in progress
    [InlineData(4)] // two initialized RSI readings in a window of three
    public void Reset_during_either_warm_up_discards_the_entire_prefix(int length)
    {
        StochasticRelativeStrengthIndex indicator = new(2, 3);
        for (int i = 0; i < length; i++)
        {
            indicator.UpdateRaw(100m - i);
        }

        indicator.Reset();
        Assert.False(indicator.HasInputs);
        Assert.False(indicator.IsInitialized);
        foreach (decimal close in new[] { 10m, 12m, 10m, 14m })
        {
            indicator.UpdateRaw(close);
            Assert.False(indicator.IsInitialized);
            Assert.Equal(0m, indicator.Value);
        }

        indicator.UpdateRaw(14m);
        Assert.True(indicator.IsInitialized);
        Assert.Equal(100m, indicator.Value);
    }

    [Theory]
    [InlineData(0, 3, "rsiPeriod")]
    [InlineData(-1, 3, "rsiPeriod")]
    [InlineData(2, 0, "rangePeriod")]
    [InlineData(2, -1, "rangePeriod")]
    public void An_invalid_lookback_is_rejected_by_name(int rsiPeriod, int rangePeriod, string parameter)
    {
        Assert.Throws<ArgumentOutOfRangeException>(parameter, () => new StochasticRelativeStrengthIndex(rsiPeriod, rangePeriod));
    }
}
