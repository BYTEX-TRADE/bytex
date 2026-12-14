using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Ultimate Oscillator (Larry Williams):
//   BP_i = Close_i - min(Low_i, Close_{i-1})
//   TR_i = max(High_i, Close_{i-1}) - min(Low_i, Close_{i-1})
//   Avg_k = sum(BP over k) / sum(TR over k)
//   UO = 100 * (4 * Avg_short + 2 * Avg_medium + Avg_long) / 7
public class UltimateOscillatorTests
{
    [Fact]
    public void Matches_independent_from_scratch_reference_across_real_bars()
    {
        const int shortPeriod = 3;
        const int mediumPeriod = 5;
        const int longPeriod = 8;

        UltimateOscillator uo = new(shortPeriod, mediumPeriod, longPeriod);
        Ohlcv[] bars = Series.Bars;

        decimal[] bp = new decimal[bars.Length];
        decimal[] tr = new decimal[bars.Length];

        for (int i = 0; i < bars.Length; i++)
        {
            uo.Update(Make.Bar(bars[i]));

            if (i == 0)
            {
                Assert.True(uo.HasInputs);
                Assert.False(uo.IsInitialized);
                continue;
            }

            decimal prevClose = bars[i - 1].Close;
            decimal trueLow = Math.Min(bars[i].Low, prevClose);
            decimal trueHigh = Math.Max(bars[i].High, prevClose);
            bp[i] = bars[i].Close - trueLow;
            tr[i] = trueHigh - trueLow;

            if (i < longPeriod)
            {
                Assert.False(uo.IsInitialized, $"bar {i}");
                continue;
            }

            Assert.True(uo.IsInitialized, $"bar {i}");

            decimal avgShort = WindowRatio(bp, tr, i, shortPeriod);
            decimal avgMedium = WindowRatio(bp, tr, i, mediumPeriod);
            decimal avgLong = WindowRatio(bp, tr, i, longPeriod);
            decimal expected = 100m * ((4m * avgShort) + (2m * avgMedium) + avgLong) / 7m;

            Check.Close(expected, uo.Value, because: $"bar {i}");
            Assert.InRange(uo.Value, 0m, 100m);
        }
    }

    [Fact]
    public void Flat_bars_produce_neutral_fifty_without_division_by_zero()
    {
        UltimateOscillator uo = new(2, 3, 4);
        for (int i = 0; i < 6; i++)
        {
            uo.Update(Make.Bar(100m, 100m, 100m));
        }

        Assert.True(uo.IsInitialized);
        Assert.Equal(50m, uo.Value);
    }

    [Fact]
    public void Closing_at_every_true_high_reads_one_hundred_and_every_true_low_reads_zero()
    {
        UltimateOscillator bull = new(2, 3, 4);
        bull.Update(Make.Bar(100m, 95m, 100m));
        for (int i = 1; i <= 5; i++)
        {
            decimal basePrice = 100m + (i * 5m);
            bull.Update(Make.Bar(basePrice + 5m, basePrice, basePrice + 5m));
        }

        Assert.True(bull.IsInitialized);
        Check.Close(100m, bull.Value);

        UltimateOscillator bear = new(2, 3, 4);
        bear.Update(Make.Bar(200m, 195m, 195m));
        for (int i = 1; i <= 5; i++)
        {
            decimal basePrice = 195m - (i * 5m);
            bear.Update(Make.Bar(basePrice + 5m, basePrice, basePrice));
        }

        Assert.True(bear.IsInitialized);
        Check.Close(0m, bear.Value);
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        UltimateOscillator uo = new(3, 5, 8);
        decimal[] firstPass = new decimal[15];
        for (int i = 0; i < 15; i++)
        {
            uo.Update(Make.Bar(Series.Bars[i]));
            firstPass[i] = uo.Value;
        }

        uo.Reset();
        Assert.False(uo.HasInputs);
        Assert.False(uo.IsInitialized);
        Assert.Equal(0m, uo.Value);

        for (int i = 0; i < 15; i++)
        {
            uo.Update(Make.Bar(Series.Bars[i]));
            Check.Close(firstPass[i], uo.Value, because: $"replay bar {i}");
        }
    }

    [Theory]
    [InlineData(0, 14, 28)]
    [InlineData(-1, 14, 28)]
    [InlineData(7, 7, 28)]
    [InlineData(7, 5, 28)]
    [InlineData(7, 14, 14)]
    [InlineData(7, 14, 10)]
    public void Rejects_invalid_or_non_increasing_periods(int shortPeriod, int mediumPeriod, int longPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new UltimateOscillator(shortPeriod, mediumPeriod, longPeriod));
    }

    [Fact]
    public void Refuses_raw_values_quotes_and_trades()
    {
        UltimateOscillator uo = new();

        Assert.Throws<NotSupportedException>(() => uo.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => uo.Update(Make.Quote(99m, 101m)));
        Assert.Throws<NotSupportedException>(() => uo.Update(Make.Trade(100m)));
    }

    private static decimal WindowRatio(decimal[] bp, decimal[] tr, int endIndex, int period)
    {
        decimal bpSum = 0m;
        decimal trSum = 0m;
        for (int j = endIndex - period + 1; j <= endIndex; j++)
        {
            bpSum += bp[j];
            trSum += tr[j];
        }

        return trSum == 0m ? 0.5m : bpSum / trSum;
    }
}
