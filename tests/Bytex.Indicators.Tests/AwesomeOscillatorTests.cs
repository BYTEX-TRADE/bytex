using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Awesome oscillator: SMA(fast) - SMA(slow) of the median price (high + low) / 2, conventionally 5 and 34.
// It is initialized once the slow window is full; before that the slow average covers fewer bars than
// the definition means.
public class AwesomeOscillatorTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // fast = 2, slow = 3
        // bar   H   L    median   SMA(2)              SMA(3)               AO
        // 1     12  8    10
        // 2     14  10   12       (10 + 12) / 2 = 11
        // 3     16  12   14       (12 + 14) / 2 = 13  (10 + 12 + 14) / 3 = 12   1
        // 4     10  6    8        (14 + 8) / 2 = 11   (12 + 14 + 8) / 3 = 34/3  11 - 34/3 = -1/3
        AwesomeOscillator ao = new(2, 3);

        ao.Update(Make.Bar(high: 12m, low: 8m, close: 12m));
        Assert.False(ao.IsInitialized);

        ao.Update(Make.Bar(high: 14m, low: 10m, close: 10m));
        Check.Close(11m, ao.FastAverage);
        Assert.False(ao.IsInitialized);

        ao.Update(Make.Bar(high: 16m, low: 12m, close: 12m));
        Check.Close(13m, ao.FastAverage);
        Check.Close(12m, ao.SlowAverage);
        Check.Close(1m, ao.Value);
        Assert.True(ao.IsInitialized);

        ao.Update(Make.Bar(high: 10m, low: 6m, close: 10m));
        Check.Close(11m, ao.FastAverage);
        Check.Close(34m / 3m, ao.SlowAverage);
        Check.Close(-1m / 3m, ao.Value);
    }

    [Fact]
    public void The_close_does_not_feed_it()
    {
        // The median price is the definition, so two runs differing only in closes agree exactly.
        // An implementation averaging closes would separate them on the first bar.
        AwesomeOscillator first = new(2, 3);
        AwesomeOscillator second = new(2, 3);
        foreach ((decimal high, decimal low) in new[] { (12m, 8m), (14m, 10m), (16m, 12m), (10m, 6m) })
        {
            first.Update(Make.Bar(high, low, close: high));
            second.Update(Make.Bar(high, low, close: low));
            Assert.Equal(first.Value, second.Value);
        }
    }

    [Theory]
    [InlineData(5, 34)]
    [InlineData(3, 10)]
    public void Every_initialized_bar_matches_a_naive_reference(int fastPeriod, int slowPeriod)
    {
        // The reference is the definition written out plainly over the median prices, not the
        // engine's moving-average class.
        decimal[] medians = Series.Bars.Select(b => (b.High + b.Low) / 2m).ToArray();
        AwesomeOscillator ao = new(fastPeriod, slowPeriod);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            ao.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(i + 1 >= slowPeriod, ao.IsInitialized);
            if (ao.IsInitialized)
            {
                decimal fast = medians.Skip(i + 1 - fastPeriod).Take(fastPeriod).Average();
                decimal slow = medians.Skip(i + 1 - slowPeriod).Take(slowPeriod).Average();
                Check.Close(fast, ao.FastAverage, because: $"fast, index {i}");
                Check.Close(slow, ao.SlowAverage, because: $"slow, index {i}");
                Check.Close(fast - slow, ao.Value, because: $"value, index {i}");
            }
        }
    }

    [Fact]
    public void The_default_periods_are_five_and_thirty_four_and_it_waits_for_the_slow_one()
    {
        AwesomeOscillator ao = new();
        Assert.Equal(5, ao.FastPeriod);
        Assert.Equal(34, ao.SlowPeriod);
        Assert.Equal("AO(5,34)", ao.Name);

        for (int i = 1; i <= 33; i++)
        {
            ao.Update(Make.Bar(high: 101m, low: 99m, close: 100m));
            Assert.True(ao.HasInputs);
            Assert.False(ao.IsInitialized, $"after {i} bars");
        }

        ao.Update(Make.Bar(high: 101m, low: 99m, close: 100m));
        Assert.True(ao.IsInitialized);
        Assert.Equal(0m, ao.Value); // a flat median price has no momentum either way
    }

    [Fact]
    public void Raw_values_are_treated_as_median_prices()
    {
        AwesomeOscillator ao = new(2, 3);
        foreach (decimal median in new[] { 10m, 12m, 14m })
        {
            ao.UpdateRaw(median);
        }

        Check.Close(1m, ao.Value); // the hand-computed table above, fed its medians directly
    }

    [Theory]
    [InlineData(0, 34)]
    [InlineData(5, 0)]
    [InlineData(-5, 34)]
    [InlineData(5, -34)]
    public void A_period_below_one_is_rejected(int fastPeriod, int slowPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AwesomeOscillator(fastPeriod, slowPeriod));
    }

    [Theory]
    [InlineData(34, 34)]
    [InlineData(35, 34)]
    public void A_fast_period_that_is_not_faster_is_rejected(int fastPeriod, int slowPeriod)
    {
        // Equal averages differ by zero for ever, and a longer "fast" average reads the
        // oscillator backwards. Both are refused where the mistake was made.
        Assert.Throws<ArgumentException>(() => new AwesomeOscillator(fastPeriod, slowPeriod));
    }

    [Fact]
    public void Reset_forgets_both_windows()
    {
        AwesomeOscillator ao = new(2, 3);
        ao.Update(Make.Bar(high: 1000m, low: 900m, close: 950m));
        ao.Update(Make.Bar(high: 1000m, low: 900m, close: 950m));

        ao.Reset();

        Assert.False(ao.HasInputs);
        Assert.False(ao.IsInitialized);
        Assert.Equal(0m, ao.Value);
        Assert.Equal(0m, ao.FastAverage);
        Assert.Equal(0m, ao.SlowAverage);

        foreach (decimal median in new[] { 10m, 12m, 14m })
        {
            ao.UpdateRaw(median);
        }

        Check.Close(1m, ao.Value); // would be far from 1 if the old 950 medians had survived
    }
}
