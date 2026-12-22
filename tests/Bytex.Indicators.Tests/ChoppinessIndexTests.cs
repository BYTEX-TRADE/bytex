using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CHOP = 100 * log10(sum of true ranges / (highest high - lowest low)) / log10(period).
// True range uses the previous close; the first bar's true range is its high-low range.
// The value is reported only once the window is full, and a zero price range reads 100.
public class ChoppinessIndexTests
{
    [Fact]
    public void A_clean_trend_at_period_two_gives_zero()
    {
        // TR = 1, then max(1, |3-2|, |2-2|) = 1; sum 2 over a range of 3 - 1 = 2, ratio 1, log10(1) = 0.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));

        Assert.True(chop.IsInitialized);
        Check.Close(0m, chop.Value);
    }

    [Fact]
    public void A_sideways_market_at_period_two_gives_one_hundred()
    {
        // Two repetitions of (2, 0, 1): TR = 2 each, sum 4 over a range of 2, ratio 2,
        // and log10(2) / log10(2) = 1.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));

        Check.Close(100m, chop.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // Period 3. H, L, C and the true range of each bar:
        // 10, 8, 9    TR = 2                       (first bar: high - low)
        // 12, 9, 11   TR = max(3, |12-9|, |9-9|) = 3
        // 11, 9, 10   TR = max(2, |11-11|, |9-11|) = 2
        // Sum of true ranges 7, overall range 12 - 8 = 4, ratio 1.75.
        // CHOP = 100 * log10(1.75) / log10(3) = 50.93842420185073858688740783969360094673...
        // (logarithms evaluated independently of the indicator, at 40 digits).
        ChoppinessIndex chop = new(3);
        chop.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        chop.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));

        Assert.True(chop.IsInitialized);
        Check.Close(50.93842420185073858688740783969360094673m, chop.Value, 0.000000000000000000000001m);
    }

    [Fact]
    public void The_window_rolls_old_bars_out()
    {
        // Period 2, after the sideways pair above a trending bar replaces the oldest:
        // window (2,0,1), (4,2,4): TR of the second is max(2, |4-1|, |2-1|) = 3, and the
        // first bar's stored TR is 2, so the sum is 5 over a range of 4 - 0 = 4, ratio 1.25.
        // CHOP = 100 * log10(1.25) / log10(2) = 32.19280948873623478703194294893901758648...
        // (evaluated independently of the indicator, at 40 digits).
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 4m, low: 2m, close: 4m));

        Check.Close(32.19280948873623478703194294893901758648m, chop.Value, 0.000000000000000000000001m);
    }

    [Fact]
    public void A_flat_market_reads_one_hundred()
    {
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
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
        }

        chop.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.True(chop.IsInitialized);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-3)]
    public void A_period_below_two_is_refused(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period));
    }

    [Fact]
    public void Reset_clears_the_window_and_the_previous_close()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        Assert.Equal(100m, chop.Value);

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // The same clean trend as the first test, with no previous close carried over.
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Check.Close(0m, chop.Value);
    }

    [Fact]
    public void Raw_values_are_flat_bars()
    {
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(10m);
        chop.UpdateRaw(10m);

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }
}
