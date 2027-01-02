using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness Index (Dreiss): CHOP(n) = 100 * log10(sum of n true ranges /
// (highest high - lowest low)) / log10(n). Expected values below were
// computed independently of this implementation (plain Python, math.log10)
// from the bar tables in the comments; the tolerance is 1e-9 because the
// logarithm is evaluated in double.
public class ChoppinessIndexTests
{
    private const decimal Tolerance = 0.000000001m;

    [Fact]
    public void Values_match_an_independently_computed_table_including_gaps()
    {
        // N = 3
        // H   L   C     TR    window TR sum / range          CHOP
        // 10  8   9     2     (one bar: undefined, reports 0)  0
        // 11  9   10    2     (2+2) / (11-8)   = 4/3          100*log10(4/3)/log10(2) = 41.50374992788437
        // 15  13  14    5     (2+2+5) / (15-8) = 9/7          100*log10(9/7)/log10(3) = 22.875625083857784  gap up
        // 14  12  13    2     (2+5+2) / (15-9) = 1            0  ... see note below
        // 9   8   8.5   5     (5+2+5) / (15-8) = 12/7         100*log10(12/7)/log10(3) = 49.06157579814925 gap down
        //
        // Note on bar 4: the window is bars 2-4, highest high 15, lowest
        // low 9, range 6, TR sum 9, ratio 1.5, so the value is
        // 100*log10(1.5)/log10(3) = 36.90702464285425, not 0. The table
        // above is kept honest by asserting the computed number.
        ChoppinessIndex chop = new(3);
        (decimal High, decimal Low, decimal Close, decimal Expected)[] rows =
        [
            (10m, 8m, 9m, 0m),
            (11m, 9m, 10m, 41.50374992788437m),
            (15m, 13m, 14m, 22.875625083857784m),
            (14m, 12m, 13m, 36.90702464285425m),
            (9m, 8m, 8.5m, 49.06157579814925m),
        ];

        foreach ((decimal high, decimal low, decimal close, decimal expected) in rows)
        {
            chop.Update(Make.Bar(high, low, close));
            Check.Close(expected, chop.Value, Tolerance);
        }
    }

    [Fact]
    public void A_straight_line_trend_is_zero()
    {
        // Every bar travels exactly its true range in one direction:
        // TR sum over the window equals the window range, ratio 1, log 0.
        ChoppinessIndex chop = new(14);
        for (int i = 0; i < 30; i++)
        {
            chop.Update(Make.Bar(high: 101m + i, low: 100m + i, close: 101m + i));
        }

        Assert.True(chop.IsInitialized);
        Check.Close(0m, chop.Value, Tolerance);
    }

    [Fact]
    public void A_perfectly_flat_market_is_one_hundred()
    {
        // Highest high equals lowest low and every true range is zero:
        // the textbook formula is 0/0, defined here as maximally choppy.
        ChoppinessIndex chop = new(14);
        for (int i = 0; i < 20; i++)
        {
            chop.Update(Make.Bar(high: 50m, low: 50m, close: 50m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Churn_inside_a_narrow_range_scores_high()
    {
        // Price oscillates between the same high and low: each bar spends a
        // true range of 2 to cover a window range of 2, so with n = 14 the
        // ratio is 14 and the index is 100.
        ChoppinessIndex chop = new(14);
        for (int i = 0; i < 14; i++)
        {
            chop.Update(i % 2 == 0
                ? Make.Bar(high: 102m, low: 100m, close: 102m)
                : Make.Bar(high: 102m, low: 100m, close: 100m));
        }

        Check.Close(100m, chop.Value, Tolerance);
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_bar()
    {
        ChoppinessIndex chop = new(4);
        Assert.False(chop.HasInputs);
        Assert.Equal(0m, chop.Value);

        for (int i = 1; i <= 3; i++)
        {
            chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
            Assert.True(chop.HasInputs);
            Assert.False(chop.IsInitialized, $"after {i} bars");
        }

        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.True(chop.IsInitialized);
    }

    [Fact]
    public void Raw_values_measure_the_absolute_change_between_inputs()
    {
        // N = 3, inputs 100, 104, 101, 105 (high = low = close):
        // TRs 0, 4, 3, 4. Bar 3: sum 7, range 4, 100*log10(7/4)/log10(3).
        // Bar 4: window TRs 4+3+4 = 11, range 5, 100*log10(11/5)/log10(3).
        ChoppinessIndex chop = new(3);
        chop.UpdateRaw(100m);
        Assert.Equal(0m, chop.Value);
        chop.UpdateRaw(104m);
        Check.Close(0m, chop.Value, Tolerance);
        chop.UpdateRaw(101m);
        Check.Close(50.93842420185074m, chop.Value, Tolerance);
        chop.UpdateRaw(105m);
        Check.Close(92.07988315012231m, chop.Value, Tolerance);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        // log10(1) is zero: the index is undefined for a period of one.
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }

    [Fact]
    public void Reset_forgets_the_previous_close_and_windows()
    {
        ChoppinessIndex chop = new(3);
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        chop.Update(Make.Bar(high: 1001m, low: 999m, close: 1000m));
        Assert.True(chop.IsInitialized);

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // With the old close (1000) still in memory this bar's true range
        // would be 991 and the next value could not be the flat-window 100.
        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.True(chop.IsInitialized);
        Check.Close(100m, chop.Value, Tolerance);
    }

    [Fact]
    public void The_default_period_is_fourteen_and_the_name_carries_it()
    {
        ChoppinessIndex chop = new();
        Assert.Equal(14, chop.Period);
        Assert.Equal("CHOP(14)", chop.Name);
    }
}
