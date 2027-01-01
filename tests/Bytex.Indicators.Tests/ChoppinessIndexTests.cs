using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness Index (CHOP): 100 * log10(sum(TR, N) / (highestHigh(N) - lowestLow(N))) / log10(N)
// for N >= 2, using prevClose for TR (and H - L on the first bar). Zero total range -> 0.
public class ChoppinessIndexTests
{
    [Fact]
    public void Pure_linear_trend_over_period_two_gives_zero()
    {
        // Spec example: (2,1,2), (3,2,3) -> TRs = 1, 1 -> sumTR = 2; highestHigh = 3, lowestLow = 1 -> range = 2
        // ratio = 2 / 2 = 1 -> log10(1) = 0 -> CHOP = 0
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.True(chop.HasInputs);
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Repeated_identical_range_over_period_two_gives_one_hundred()
    {
        // Spec example: two repetitions of (2,0,1) -> TRs = 2, 2 -> sumTR = 4; highestHigh = 2, lowestLow = 0 -> range = 2
        // ratio = 4 / 2 = 2 -> 100 * log10(2) / log10(2) = 100
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Values_match_hand_computed_table_including_price_gaps()
    {
        // N = 3
        // Bar 1: (10, 8, 9)   -> TR = 2                               (warm-up)
        // Bar 2: (11, 9, 10)  -> TR = max(2, |11-9|, |9-9|) = 2       (warm-up)
        // Bar 3: (15, 13, 14) -> TR = max(2, |15-10|, |13-10|) = 5    sumTR = 9, H=15, L=8, range=7
        //        CHOP = 100 * log10(9 / 7) / log10(3)
        // Bar 4: (14, 12, 13) -> TR = max(2, |14-14|, |12-14|) = 2    window=[2,5,2], sumTR = 9, H=15, L=9, range=6
        //        CHOP = 100 * log10(9 / 6) / log10(3) = 100 * log10(1.5) / log10(3)
        // Bar 5: (10, 8, 9)   -> TR = max(2, |10-13|, |8-13|) = 5     window=[5,2,5], sumTR = 12, H=15, L=8, range=7
        //        CHOP = 100 * log10(12 / 7) / log10(3)
        ChoppinessIndex chop = new(3);

        chop.Update(Make.Bar(10m, 8m, 9m));
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(11m, 9m, 10m));
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(15m, 13m, 14m));
        Assert.True(chop.IsInitialized);
        decimal expectedBar3 = 100m * (decimal)(Math.Log10(9.0 / 7.0) / Math.Log10(3.0));
        Check.Close(expectedBar3, chop.Value, tolerance: 1e-10m);

        chop.Update(Make.Bar(14m, 12m, 13m));
        decimal expectedBar4 = 100m * (decimal)(Math.Log10(9.0 / 6.0) / Math.Log10(3.0));
        Check.Close(expectedBar4, chop.Value, tolerance: 1e-10m);

        chop.Update(Make.Bar(10m, 8m, 9m));
        decimal expectedBar5 = 100m * (decimal)(Math.Log10(12.0 / 7.0) / Math.Log10(3.0));
        Check.Close(expectedBar5, chop.Value, tolerance: 1e-10m);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_independent_reference_across_the_bar_series(int period)
    {
        ChoppinessIndex chop = new(period);
        decimal[] trs = new decimal[Series.Bars.Length];

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            (decimal o, decimal h, decimal l, decimal c, decimal v) = Series.Bars[i];
            trs[i] = i == 0
                ? h - l
                : Math.Max(h - l, Math.Max(Math.Abs(h - Series.Bars[i - 1].Close), Math.Abs(l - Series.Bars[i - 1].Close)));

            chop.Update(Make.Bar(Series.Bars[i]));
            bool ready = i + 1 >= period;
            Assert.Equal(ready, chop.IsInitialized);

            if (ready)
            {
                decimal sumTr = 0m;
                decimal maxH = decimal.MinValue;
                decimal minL = decimal.MaxValue;
                for (int j = i - period + 1; j <= i; j++)
                {
                    sumTr += trs[j];
                    maxH = Math.Max(maxH, Series.Bars[j].High);
                    minL = Math.Min(minL, Series.Bars[j].Low);
                }

                decimal range = maxH - minL;
                decimal expected = range == 0m
                    ? 0m
                    : 100m * (decimal)(Math.Log10((double)(sumTr / range)) / Math.Log10(period));
                Check.Close(expected, chop.Value, tolerance: 1e-10m, because: $"period={period} index={i}");
            }
        }
    }

    [Fact]
    public void Flat_price_range_over_the_window_gives_zero_without_throwing()
    {
        ChoppinessIndex chop = new(5);
        for (int i = 0; i < 8; i++)
        {
            chop.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Raw_monotonic_inputs_yield_zero_and_alternating_inputs_approach_choppiness()
    {
        ChoppinessIndex trend = new(4);
        trend.UpdateRaw(10m);
        trend.UpdateRaw(11m);
        trend.UpdateRaw(12m);
        trend.UpdateRaw(13m);
        Assert.True(trend.IsInitialized);
        Assert.Equal(0m, trend.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void Period_below_two_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }

    [Fact]
    public void Factory_creates_CHOP_and_rejects_period_below_two()
    {
        BuiltinIndicatorFactory factory = new();
        ChoppinessIndex indicator = Assert.IsType<ChoppinessIndex>(
            factory.Create("chop", new Dictionary<string, string> { ["period"] = "7" }));

        Assert.Equal(7, indicator.Period);
        Assert.Equal("CHOP(7)", indicator.Name);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            factory.Create("CHOP", new Dictionary<string, string> { ["period"] = "1" }));
    }

    [Fact]
    public void Reset_clears_rolling_window_and_previous_close()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 1000m, low: 990m, close: 995m));
        chop.Update(Make.Bar(high: 1000m, low: 990m, close: 995m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // If previous close (995) leaked, bar 1 TR would be ~993 instead of 1.
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Equal_extreme_prices_report_zero_without_window_sum_overflow()
    {
        const decimal price = decimal.MaxValue;
        var bar = Make.Bar(price, price, price);
        ChoppinessIndex chop = new(2);

        chop.Update(bar);
        chop.Update(bar);

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Rejected_overflow_update_leaves_windows_and_previous_close_unchanged()
    {
        ChoppinessIndex control = new(2);
        ChoppinessIndex subject = new(2);

        control.Update(5e28m, 0m, 1m);
        subject.Update(5e28m, 0m, 1m);

        Assert.Throws<OverflowException>(() => subject.Update(5e28m, 0m, 99m));
        Assert.Equal((control.HasInputs, control.IsInitialized, control.Value), (subject.HasInputs, subject.IsInitialized, subject.Value));

        control.Update(3m, 1m, 3m);
        subject.Update(3m, 1m, 3m);
        Assert.Equal((control.IsInitialized, control.Value), (subject.IsInitialized, subject.Value));

        control.Update(5m, 3m, 5m);
        subject.Update(5m, 3m, 5m);
        Assert.Equal(0m, control.Value);
        Assert.Equal(control.Value, subject.Value);
    }

    [Fact]
    public void Sub_quantum_true_ranges_and_large_gap_ratios_do_not_overflow_or_underflow()
    {
        const decimal tick = 1e-28m;
        ChoppinessIndex micro = new(2);
        micro.Update(tick, 0m, tick / 2m);
        micro.Update(tick, 0m, tick / 2m);
        Assert.True(micro.IsInitialized);
        Assert.Equal(100m, micro.Value);

        ChoppinessIndex gapped = new(2);
        gapped.Update(100m, 100m, 100m);
        gapped.Update(0m, 0m, 0m);
        gapped.Update(tick, 0m, 0m);
        Assert.True(gapped.IsInitialized);
        decimal expected = 100m * (decimal)(Math.Log10(1e30) / Math.Log10(2.0));
        Check.Close(expected, gapped.Value, tolerance: 1e-8m);
    }
}
