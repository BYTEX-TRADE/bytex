using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness Index (E.W. Dreiss, Commodities / Futures Magazine, 1993):
// CHOP(n) = 100 * log10(sum(TR, n) / (max(High, n) - min(Low, n))) / log10(n).
// First bar TR = High - Low; subsequent bars use prevClose. Zero total range reports 100.
public class ChoppinessIndexTests
{
    [Fact]
    public void Period_two_trending_bars_give_zero()
    {
        // (high, low, close) = (2, 1, 2), (3, 2, 3) -> TRs: 1, 1 -> sum = 2, range = 3 - 1 = 2 -> log10(1) = 0.
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Period_two_repeated_identical_bars_give_hundred()
    {
        // (high, low, close) = (2, 0, 1), (2, 0, 1) -> TRs: 2, 2 -> sum = 4, range = 2 - 0 = 2 -> ratio = 2 -> 100.
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Period_four_with_ratio_two_gives_fifty()
    {
        // Bars: (1,0,1), (1,0,1), (2,1,2), (2,1,2)
        // TRs: 1, max(1, |1-1|, |0-1|)=1, max(1, |2-1|, |1-1|)=1, max(1, |2-2|, |1-2|)=1 -> sum = 4.
        // Window high = 2, low = 0 -> range = 2 -> ratio = 4 / 2 = 2 -> 100 * log10(2) / log10(4) = 50.
        ChoppinessIndex chop = new(4);
        (decimal High, decimal Low, decimal Close)[] bars =
        [
            (1m, 0m, 1m),
            (1m, 0m, 1m),
            (2m, 1m, 2m),
            (2m, 1m, 2m),
        ];

        foreach ((decimal high, decimal low, decimal close) in bars)
        {
            chop.Update(Make.Bar(high, low, close));
        }

        Assert.True(chop.IsInitialized);
        Check.Close(50m, chop.Value, tolerance: 0.000000000001m);
    }

    [Fact]
    public void True_range_includes_overnight_gaps_from_previous_close()
    {
        // Period = 2:
        // Bar 1: (10, 8, 9)   -> TR = 2
        // Bar 2: (15, 13, 14) -> TR = max(2, |15-9|, |13-9|) = 6; sum = 8; high = 15, low = 8, range = 7
        // Expected: 100 * log10(8 / 7) / log10(2)
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        chop.Update(Make.Bar(high: 15m, low: 13m, close: 14m));

        decimal expected = 100m * (decimal)(Math.Log10(8.0 / 7.0) / Math.Log10(2.0));
        Assert.True(chop.IsInitialized);
        Check.Close(expected, chop.Value, tolerance: 0.000000000001m);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period)
    {
        decimal?[] expected = NaiveChop(Series.Bars, period);
        ChoppinessIndex chop = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(expected[i].HasValue, chop.IsInitialized);
            if (expected[i] is { } want)
            {
                Check.Close(want, chop.Value, tolerance: 0.000000000001m, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_bar()
    {
        ChoppinessIndex chop = new(4);
        Assert.False(chop.HasInputs);

        for (int i = 1; i <= 3; i++)
        {
            chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
            Assert.True(chop.HasInputs);
            Assert.False(chop.IsInitialized, $"after {i} bars");
            Assert.Equal(0m, chop.Value);
        }

        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.True(chop.IsInitialized);
    }

    [Fact]
    public void Flat_zero_range_bars_report_hundred()
    {
        ChoppinessIndex chop = new(5);
        for (int i = 0; i < 5; i++)
        {
            chop.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);

        chop.Reset();
        for (int i = 0; i < 5; i++)
        {
            chop.UpdateRaw(50m);
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_period_below_two_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }

    [Fact]
    public void Reset_forgets_the_previous_close_and_window()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // If _lastClose (1000) leaked across Reset(), this pair would have a massive gap TR instead of 0.
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    private static decimal?[] NaiveChop(Ohlcv[] bars, int period)
    {
        decimal[] tr = new decimal[bars.Length];
        for (int i = 0; i < bars.Length; i++)
        {
            decimal range = bars[i].High - bars[i].Low;
            if (i > 0)
            {
                decimal prevClose = bars[i - 1].Close;
                range = Math.Max(range, Math.Max(Math.Abs(bars[i].High - prevClose), Math.Abs(bars[i].Low - prevClose)));
            }

            tr[i] = range;
        }

        decimal?[] result = new decimal?[bars.Length];
        for (int i = period - 1; i < bars.Length; i++)
        {
            decimal trSum = 0m;
            decimal high = decimal.MinValue;
            decimal low = decimal.MaxValue;
            for (int j = i - period + 1; j <= i; j++)
            {
                trSum += tr[j];
                high = Math.Max(high, bars[j].High);
                low = Math.Min(low, bars[j].Low);
            }

            decimal totalRange = high - low;
            if (totalRange == 0m)
            {
                result[i] = 100m;
            }
            else
            {
                decimal ratio = trSum / totalRange;
                result[i] = ratio <= 1m ? 0m : 100m * (decimal)(Math.Log10((double)ratio) / Math.Log10(period));
            }
        }

        return result;
    }
}
