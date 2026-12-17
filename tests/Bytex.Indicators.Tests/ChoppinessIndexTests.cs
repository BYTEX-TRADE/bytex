using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness Index: 100 * log10(sum(TR) / (highestHigh - lowestLow)) / log10(N) over the last N bars, with
// TR = max(H - L, |H - prevClose|, |L - prevClose|) and the first bar's TR equal to H - L.
// The ratio is derived by hand below; the expected values use natural logarithms, a different routine from the
// base-10 one in the indicator, and the base-10 identity log10(x) / log10(N) = ln(x) / ln(N).
public class ChoppinessIndexTests
{
    // Math.Log10 on a double is good to about 1e-15 of its result, which is at most 100.
    private const decimal Tolerance = 0.000000001m;

    [Fact]
    public void A_window_whose_true_ranges_add_up_to_its_own_range_scores_zero()
    {
        // N = 2: TR1 = 1, TR2 = max(1, |3 - 2|, |2 - 2|) = 1, sum 2 over a range of 3 - 1 = 2, ratio 1.
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(2m, 1m, 2m));
        chop.Update(Make.Bar(3m, 2m, 3m));

        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void A_window_that_keeps_returning_over_the_same_range_scores_one_hundred()
    {
        // N = 2: two bars (2, 0, 1) have TR 2 and 2, sum 4 over a range of 2, ratio 2 = N.
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(2m, 0m, 1m));
        chop.Update(Make.Bar(2m, 0m, 1m));

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table_including_gaps()
    {
        // N = 3
        // H   L   C     TR                                 window TR sum   window range           ratio
        // 10  8   9     2                                  -               -                      not full
        // 11  9   10    max(2, |11-9|, |9-9|)      = 2     -               -                      not full
        // 15  13  14    max(2, |15-10|, |13-10|)   = 5     2+2+5   = 9     15 - 8  = 7            9/7
        // 14  12  13    max(2, |14-14|, |12-14|)   = 2     2+5+2   = 9     15 - 9  = 6            3/2
        // 9   8   8.5   max(1, |9-13|, |8-13|)     = 5     5+2+5   = 12    15 - 8  = 7            12/7
        ChoppinessIndex chop = new(3);
        (decimal High, decimal Low, decimal Close, double? Ratio)[] rows =
        [
            (10m, 8m, 9m, null),
            (11m, 9m, 10m, null),
            (15m, 13m, 14m, 9d / 7d),
            (14m, 12m, 13m, 3d / 2d),
            (9m, 8m, 8.5m, 12d / 7d),
        ];

        foreach ((decimal high, decimal low, decimal close, double? ratio) in rows)
        {
            chop.Update(Make.Bar(high, low, close));

            if (ratio is { } r)
            {
                Check.Close((decimal)(100d * Math.Log(r) / Math.Log(3d)), chop.Value, Tolerance);
            }
        }
    }

    [Fact]
    public void It_is_initialized_once_a_full_period_of_bars_has_arrived()
    {
        ChoppinessIndex chop = new(3);

        chop.Update(Make.Bar(10m, 8m, 9m));
        chop.Update(Make.Bar(11m, 9m, 10m));
        Assert.True(chop.HasInputs);
        Assert.False(chop.IsInitialized);

        chop.Update(Make.Bar(15m, 13m, 14m));
        Assert.True(chop.IsInitialized);
    }

    [Fact]
    public void A_window_with_no_price_range_reports_zero()
    {
        ChoppinessIndex chop = new(3);

        for (int i = 0; i < 4; i++)
        {
            chop.Update(Make.Bar(5m, 5m, 5m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void A_raw_value_is_a_bar_whose_high_low_and_close_are_equal()
    {
        ChoppinessIndex fromRaw = new(3);
        ChoppinessIndex fromBars = new(3);

        foreach (decimal value in new[] { 10m, 12m, 11m, 15m })
        {
            fromRaw.UpdateRaw(value);
            fromBars.Update(Make.Bar(value, value, value));
        }

        Assert.Equal(fromBars.Value, fromRaw.Value);
    }

    [Fact]
    public void Reset_returns_it_to_the_state_of_a_new_instance()
    {
        ChoppinessIndex chop = new(3);
        chop.Update(Make.Bar(10m, 8m, 9m));
        chop.Update(Make.Bar(11m, 9m, 10m));
        chop.Update(Make.Bar(15m, 13m, 14m));

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // A bar after Reset starts a new series: its true range is its own high - low, with no previous close.
        chop.Update(Make.Bar(2m, 0m, 1m));
        chop.Update(Make.Bar(2m, 0m, 1m));
        chop.Update(Make.Bar(2m, 0m, 1m));
        Check.Close(100m, chop.Value, Tolerance);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-3)]
    public void A_period_below_two_is_rejected(int period)
    {
        // log10(1) is 0, so a period of 1 would divide by zero.
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }
}
