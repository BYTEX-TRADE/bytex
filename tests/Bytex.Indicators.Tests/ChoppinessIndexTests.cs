using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Dreiss Choppiness Index (1993):
//   CHOP(N) = 100 * log10( sum_{i=t-N+1..t}(TR_i) / (max(H_i) - min(L_i)) ) / log10(N)
// where TR_0 = H_0 - L_0 and TR_t = max(H_t - L_t, |H_t - C_{t-1}|, |L_t - C_{t-1}|).
// Period must be >= 2 because log10(1) == 0.
public class ChoppinessIndexTests
{
    private static decimal?[] NaiveReference((decimal High, decimal Low, decimal Close)[] bars, int period)
    {
        decimal[] tr = new decimal[bars.Length];
        for (int i = 0; i < bars.Length; i++)
        {
            decimal hl = bars[i].High - bars[i].Low;
            if (i == 0)
            {
                tr[i] = hl;
            }
            else
            {
                decimal prevClose = bars[i - 1].Close;
                tr[i] = Math.Max(hl, Math.Max(Math.Abs(bars[i].High - prevClose), Math.Abs(bars[i].Low - prevClose)));
            }
        }

        decimal?[] output = new decimal?[bars.Length];
        double denom = Math.Log10(period);
        for (int i = period - 1; i < bars.Length; i++)
        {
            decimal sumTr = 0m;
            decimal maxHigh = decimal.MinValue;
            decimal minLow = decimal.MaxValue;
            for (int j = i - period + 1; j <= i; j++)
            {
                sumTr += tr[j];
                if (bars[j].High > maxHigh)
                {
                    maxHigh = bars[j].High;
                }

                if (bars[j].Low < minLow)
                {
                    minLow = bars[j].Low;
                }
            }

            decimal range = maxHigh - minLow;
            if (range <= 0m)
            {
                output[i] = 100m;
                continue;
            }

            double ratio = (double)sumTr / (double)range;
            output[i] = sumTr <= 0m ? 0m : (decimal)(100.0 * Math.Log10(ratio) / denom);
        }

        return output;
    }

    [Fact]
    public void Values_match_a_hand_computed_table_including_gaps()
    {
        // N = 3, verified independently to 24 decimal places (beyond double precision):
        // Bar 0: H=12, L=10, C=11   -> TR = 2
        // Bar 1: H=14, L=11, C=13   -> TR = max(3, |14-11|=3, |11-11|=0) = 3
        // Bar 2: H=15, L=12, C=14   -> TR = max(3, |15-13|=2, |12-13|=1) = 3
        //   Window [0..2]: sumTR = 2+3+3 = 8, maxH = 15, minL = 10, range = 5
        //   CHOP = 100 * ln(8/5) / ln(3) = 42.781573999644514410154094...
        // Bar 3 (gap up): H=20, L=18, C=19 -> TR = max(2, |20-14|=6, |18-14|=4) = 6
        //   Window [1..3]: sumTR = 3+3+6 = 12, maxH = 20, minL = 11, range = 9
        //   CHOP = 100 * ln(12/9) / ln(3) = 26.185950714291487419905423...
        ChoppinessIndex chop = new(3);

        chop.Update(Make.Bar(12m, 10m, 11m));
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(14m, 11m, 13m));
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(15m, 12m, 14m));
        Assert.True(chop.IsInitialized);
        Check.Close(42.781573999644514410154094m, chop.Value, tolerance: 1e-22m);

        chop.Update(Make.Bar(20m, 18m, 19m));
        Assert.True(chop.IsInitialized);
        Check.Close(26.185950714291487419905423m, chop.Value, tolerance: 1e-22m);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_the_independent_reference_on_the_bar_series(int period)
    {
        (decimal High, decimal Low, decimal Close)[] raw = Series.Bars
            .Select(b => (b.High, b.Low, b.Close))
            .ToArray();
        decimal?[] want = NaiveReference(raw, period);
        ChoppinessIndex chop = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(want[i].HasValue, chop.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, chop.Value, tolerance: 1e-8m, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void Pure_monotonic_trend_without_gaps_gives_zero()
    {
        // Each bar advances cleanly by 2 with zero overlap and zero gap: sum(TR) == max(H) - min(L) => log10(1) = 0.
        ChoppinessIndex chop = new(5);
        for (int i = 0; i < 6; i++)
        {
            decimal low = 100m + i * 2m;
            decimal high = low + 2m;
            chop.Update(Make.Bar(high, low, high));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(14)]
    public void Repeated_identical_range_bars_give_exact_one_hundred(int period)
    {
        // Every bar spans [100, 110]: sum(TR) = N * 10, range = 10 => ratio = N => 100 * ln(N) / ln(N) = 100.
        ChoppinessIndex chop = new(period);
        for (int i = 0; i < period + 2; i++)
        {
            chop.Update(Make.Bar(110m, 100m, 105m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Flat_zero_range_bars_report_one_hundred_without_dividing_by_zero()
    {
        ChoppinessIndex chop = new(4);
        for (int i = 0; i < 6; i++)
        {
            chop.Update(Make.Bar(50m, 50m, 50m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Period_two_worked_examples_match_exact_zero_and_one_hundred()
    {
        // Period 2, (2,1,2) then (3,2,3): TRs = 1 and 1, sumTR = 2, span = 3 - 1 = 2 => ratio = 1 => 0.
        ChoppinessIndex trend = new(2);
        trend.Update(Make.Bar(2m, 1m, 2m));
        Assert.False(trend.IsInitialized);
        trend.Update(Make.Bar(3m, 2m, 3m));
        Assert.True(trend.IsInitialized);
        Assert.Equal(0m, trend.Value);

        // Period 2, two repetitions of (2,0,1): TRs = 2 and 2, sumTR = 4, span = 2 - 0 = 2 => ratio = 2 => 100.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(2m, 0m, 1m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(2m, 0m, 1m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Large_gap_into_narrow_range_follows_unclamped_formula()
    {
        // Window [1..3] after bar 0 at 10:
        //   TR_1 = max(0.5, |100.5 - 10|, |100 - 10|) = 90.5
        //   TR_2 = 0.5, TR_3 = 0.5 => sumTR = 91.5, range = 100.5 - 100 = 0.5 => ratio = 183
        //   CHOP = 100 * ln(183) / ln(3) = 474.187864688559341941585625...
        ChoppinessIndex chop = new(3);
        chop.Update(Make.Bar(10m, 10m, 10m));
        chop.Update(Make.Bar(100.5m, 100m, 100.2m));
        chop.Update(Make.Bar(100.5m, 100m, 100.3m));
        chop.Update(Make.Bar(100.5m, 100m, 100.4m));

        Assert.True(chop.IsInitialized);
        Check.Close(474.187864688559341941585625m, chop.Value, tolerance: 1e-22m);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }

    [Fact]
    public void Reset_forgets_previous_close_and_window_state()
    {
        ChoppinessIndex chop = new(3);
        chop.Update(Make.Bar(1000m, 999m, 1000m));
        chop.Update(Make.Bar(1000m, 999m, 1000m));
        chop.Update(Make.Bar(1000m, 999m, 1000m));
        Assert.True(chop.IsInitialized);

        chop.Reset();
        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // If _lastClose (1000) leaked across Reset, bar 0's TR would be 990 instead of 2 and CHOP would not be 0.
        chop.Update(Make.Bar(12m, 10m, 12m));
        chop.Update(Make.Bar(14m, 12m, 14m));
        chop.Update(Make.Bar(16m, 14m, 16m));
        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Raw_updates_work_on_scalar_price_sequences()
    {
        ChoppinessIndex chop = new(3);
        chop.UpdateRaw(10m);
        chop.UpdateRaw(12m);
        chop.UpdateRaw(14m);

        Assert.True(chop.IsInitialized);
        // TRs: 0, 2, 2 => sumTR = 4, range = 14 - 10 = 4 => ratio = 1 => CHOP = 0
        Assert.Equal(0m, chop.Value);
    }
}
