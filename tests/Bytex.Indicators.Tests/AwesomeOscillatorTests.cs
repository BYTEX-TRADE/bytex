using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Awesome Oscillator (Bill Williams):
//   median_i = (High_i + Low_i) / 2
//   AO_i = SMA(fast, median)_i - SMA(slow, median)_i
public class AwesomeOscillatorTests
{
    [Fact]
    public void Matches_independent_from_scratch_reference_across_real_bars()
    {
        const int fastPeriod = 3;
        const int slowPeriod = 7;

        AwesomeOscillator ao = new(fastPeriod, slowPeriod);
        Ohlcv[] bars = Series.Bars;
        decimal[] medians = new decimal[bars.Length];

        for (int i = 0; i < bars.Length; i++)
        {
            medians[i] = (bars[i].High + bars[i].Low) / 2m;
            ao.Update(Make.Bar(bars[i]));

            if (i < slowPeriod - 1)
            {
                Assert.True(ao.HasInputs);
                Assert.False(ao.IsInitialized, $"bar {i}");
                continue;
            }

            Assert.True(ao.IsInitialized, $"bar {i}");
            decimal fastAvg = WindowAverage(medians, i, fastPeriod);
            decimal slowAvg = WindowAverage(medians, i, slowPeriod);
            Check.Close(fastAvg - slowAvg, ao.Value, because: $"bar {i}");
        }
    }

    [Fact]
    public void Flat_bars_produce_zero_and_linear_uptrend_is_strictly_positive()
    {
        AwesomeOscillator flat = new(2, 5);
        for (int i = 0; i < 6; i++)
        {
            flat.Update(Make.Bar(105m, 95m, 100m));
        }

        Assert.True(flat.IsInitialized);
        Assert.Equal(0m, flat.Value);

        AwesomeOscillator up = new(2, 5);
        for (int i = 0; i < 6; i++)
        {
            decimal m = 100m + (i * 10m);
            up.Update(Make.Bar(m + 2m, m - 2m, m));
        }

        Assert.True(up.IsInitialized);
        Assert.True(up.Value > 0m);
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        AwesomeOscillator ao = new(3, 7);
        decimal[] firstPass = new decimal[15];
        for (int i = 0; i < 15; i++)
        {
            ao.Update(Make.Bar(Series.Bars[i]));
            firstPass[i] = ao.Value;
        }

        ao.Reset();
        Assert.False(ao.HasInputs);
        Assert.False(ao.IsInitialized);
        Assert.Equal(0m, ao.Value);

        for (int i = 0; i < 15; i++)
        {
            ao.Update(Make.Bar(Series.Bars[i]));
            Check.Close(firstPass[i], ao.Value, because: $"replay bar {i}");
        }
    }

    [Theory]
    [InlineData(0, 34)]
    [InlineData(-1, 34)]
    [InlineData(5, 5)]
    [InlineData(10, 5)]
    public void Rejects_invalid_or_non_increasing_periods(int fastPeriod, int slowPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AwesomeOscillator(fastPeriod, slowPeriod));
    }

    [Fact]
    public void Refuses_raw_values_quotes_and_trades()
    {
        AwesomeOscillator ao = new();

        Assert.Throws<NotSupportedException>(() => ao.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => ao.Update(Make.Quote(99m, 101m)));
        Assert.Throws<NotSupportedException>(() => ao.Update(Make.Trade(100m)));
    }

    private static decimal WindowAverage(decimal[] values, int endIndex, int period)
    {
        decimal sum = 0m;
        for (int j = endIndex - period + 1; j <= endIndex; j++)
        {
            sum += values[j];
        }

        return sum / period;
    }
}
