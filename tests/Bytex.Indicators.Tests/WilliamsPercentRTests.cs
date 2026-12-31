using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class WilliamsPercentRTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        WilliamsPercentR wr = new(3);
        wr.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        wr.Update(Make.Bar(high: 12m, low: 9m, close: 11m));

        wr.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.True(wr.IsInitialized);
        Check.Close(-80m, wr.Value);

        wr.Update(Make.Bar(high: 13m, low: 10m, close: 13m));
        Check.Close(0m, wr.Value);

        wr.Update(Make.Bar(high: 12m, low: 10m, close: 10m));
        Check.Close(-50m, wr.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_an_independent_naive_reference(int period)
    {
        (decimal High, decimal Low, decimal Close)[] bars = new (decimal, decimal, decimal)[40];
        for (int i = 0; i < bars.Length; i++)
        {
            decimal basePrice = 100m + i * 0.7m + (i * 37 % 13) - 6m;
            decimal high = basePrice + 1.5m + (i % 5) * 0.2m;
            decimal low = basePrice - 1.2m - (i % 3) * 0.15m;
            decimal close = low + (high - low) * ((i * 7) % 11) / 10m;
            bars[i] = (high, low, close);
        }

        WilliamsPercentR wr = new(period);
        for (int i = 0; i < bars.Length; i++)
        {
            wr.Update(Make.Bar(high: bars[i].High, low: bars[i].Low, close: bars[i].Close));
            if (i + 1 < period)
            {
                Assert.True(wr.HasInputs);
                Assert.False(wr.IsInitialized, $"after {i + 1} bars");
            }
            else
            {
                decimal highest = bars[i - period + 1].High;
                decimal lowest = bars[i - period + 1].Low;
                for (int j = i - period + 2; j <= i; j++)
                {
                    highest = Math.Max(highest, bars[j].High);
                    lowest = Math.Min(lowest, bars[j].Low);
                }

                decimal range = highest - lowest;
                decimal expected = range == 0m ? -50m : (bars[i].Close - highest) / range * 100m;
                Assert.True(wr.IsInitialized, $"after {i + 1} bars");
                Check.Close(expected, wr.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void Close_on_high_gives_zero_and_close_on_low_gives_minus_one_hundred()
    {
        WilliamsPercentR wr = new(2);
        wr.Update(Make.Bar(high: 10m, low: 5m, close: 7m));

        wr.Update(Make.Bar(high: 12m, low: 6m, close: 12m));
        Assert.Equal(0m, wr.Value);

        wr.Update(Make.Bar(high: 11m, low: 4m, close: 4m));
        Assert.Equal(-100m, wr.Value);
    }

    [Fact]
    public void A_zero_range_gives_the_midpoint_instead_of_dividing_by_zero()
    {
        WilliamsPercentR wr = new(3);
        for (int i = 0; i < 6; i++)
        {
            wr.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(wr.IsInitialized);
        Assert.Equal(-50m, wr.Value);
    }

    [Fact]
    public void Raw_values_are_treated_as_bars_with_high_low_and_close_equal()
    {
        WilliamsPercentR wr = new(3);
        foreach (decimal v in new[] { 10m, 20m, 15m })
        {
            wr.UpdateRaw(v);
        }

        Assert.True(wr.IsInitialized);
        Assert.Equal(-50m, wr.Value);
    }

    [Fact]
    public void It_becomes_initialized_on_bar_period()
    {
        WilliamsPercentR wr = new(3);
        for (int i = 1; i <= 2; i++)
        {
            wr.UpdateRaw(i);
            Assert.True(wr.HasInputs);
            Assert.False(wr.IsInitialized, $"after {i} bars");
        }

        wr.UpdateRaw(3m);
        Assert.True(wr.IsInitialized);
    }

    [Fact]
    public void Reset_forgets_old_extremes()
    {
        WilliamsPercentR wr = new(3);
        wr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        wr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));
        wr.Update(Make.Bar(high: 1000m, low: 1m, close: 500m));

        wr.Reset();

        Assert.False(wr.HasInputs);
        Assert.False(wr.IsInitialized);
        Assert.Equal(0m, wr.Value);

        wr.Update(Make.Bar(high: 20m, low: 10m, close: 20m));
        Assert.Equal(0m, wr.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(period));
    }
}