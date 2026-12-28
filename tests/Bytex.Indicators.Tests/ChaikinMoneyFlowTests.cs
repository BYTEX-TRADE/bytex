using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CMF = sum(volume * (2 * close - high - low) / (high - low)) / sum(volume) over the window.
// Expected values are worked out by hand, or with exact fractions outside the engine where a comment says so.
public class ChaikinMoneyFlowTests
{
    // Bar 1 closes three quarters of the way up: multiplier 0.5, money flow 1.5. Bar 2 closes on its low: -1.
    // (1.5 - 1) / 4 = 0.125.
    [Fact]
    public void The_worked_example_reads_one_eighth()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(12m, 8m, 11m, 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 8m, 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);
    }

    // The third bar closes on its high with volume 4, and the first leaves: (-1 + 4) / 5 = 0.6.
    [Fact]
    public void The_oldest_bar_leaves_the_window()
    {
        ChaikinMoneyFlow cmf = Fed(2, (12m, 8m, 11m, 3m), (12m, 8m, 8m, 1m), (12m, 8m, 12m, 4m));

        Assert.Equal(0.6m, cmf.Value);
    }

    [Theory]
    [InlineData(12, 1)]     // on the high
    [InlineData(8, -1)]     // on the low
    [InlineData(10, 0)]     // in the middle
    public void Where_every_bar_closes_sets_the_bounds(int close, int expected)
    {
        ChaikinMoneyFlow cmf = Fed(3, (12m, 8m, close, 0.7m), (12m, 8m, close, 13m), (12m, 8m, close, 5.123m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(expected, cmf.Value);
    }

    // sum(flow) / sum(volume) over the shared series, computed with exact rational arithmetic and rounded to 24 places.
    [Theory]
    [InlineData(5, 5, "0.148330757589651495705755")]
    [InlineData(5, 6, "0.257942202184428901039398")]
    [InlineData(5, 40, "0.608558029908896060184907")]
    [InlineData(20, 20, "-0.044029989966359607795409")]
    [InlineData(20, 21, "-0.115095296493667677656322")]
    [InlineData(20, 40, "-0.049183342932797521254415")]
    public void It_matches_values_computed_with_exact_fractions(int period, int bars, string expected)
    {
        ChaikinMoneyFlow cmf = new(period);
        foreach (Ohlcv bar in Series.Bars.Take(bars))
        {
            cmf.Update(Make.Bar(bar));
        }

        Check.Close(Series.Parse(expected)[0], cmf.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(14)]
    [InlineData(40)]
    public void On_every_bar_it_equals_the_published_formula_over_the_window(int period)
    {
        decimal?[] expected = Reference.ChaikinMoneyFlow(Series.Bars, period);
        ChaikinMoneyFlow cmf = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));

            Assert.Equal(expected[i] is not null, cmf.IsInitialized);
            Check.Close(expected[i] ?? 0m, cmf.Value, because: $"period {period}, bar {i + 1}");
            Assert.InRange(cmf.Value, -1m, 1m);
        }
    }

    // The flat bar adds 0 to the flow and 3 to the volume: (1 + 0) / 4 = 0.25. Leaving its volume out would read 1.
    [Fact]
    public void A_bar_without_a_range_adds_volume_but_no_direction()
    {
        ChaikinMoneyFlow cmf = Fed(2, (12m, 8m, 12m, 1m), (12m, 12m, 12m, 3m));

        Assert.Equal(0.25m, cmf.Value);
    }

    [Fact]
    public void A_window_of_flat_bars_that_traded_is_balanced_and_ready()
    {
        ChaikinMoneyFlow cmf = Fed(2, (9m, 9m, 9m, 0.001m), (9m, 9m, 9m, 7m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void A_window_without_volume_is_not_ready_until_something_trades()
    {
        ChaikinMoneyFlow cmf = Fed(2, (12m, 8m, 12m, 0m), (12m, 8m, 12m, 0m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 12m, 2m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(1m, cmf.Value);

        // One bar with volume is still in the window, then none is.
        cmf.Update(Make.Bar(12m, 8m, 8m, 0m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(1m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 8m, 0m));
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    // A third cannot be written as a decimal. Whatever the huge bar rounded has to leave the window with it, or the small
    // bars that follow are measured against a remainder larger than they are.
    [Fact]
    public void A_huge_bar_leaves_nothing_behind_when_it_expires()
    {
        ChaikinMoneyFlow cmf = Fed(2, (4m, 1m, 2m, 1e24m), (4m, 1m, 2m, 0.001m), (4m, 1m, 4m, 0.001m));

        // Multipliers -1/3 and 1 on equal volume: 1/3.
        Check.Close(1m / 3m, cmf.Value);
    }

    [Fact]
    public void Prices_below_zero_are_read_by_their_place_in_the_range()
    {
        // From -12 to -8, a close at -9 is three quarters of the way up.
        Assert.Equal(0.5m, Fed(1, (-8m, -12m, -9m, 5m)).Value);
    }

    [Fact]
    public void A_volume_total_beyond_decimal_is_refused_and_changes_nothing()
    {
        ChaikinMoneyFlow cmf = Fed(2, (12m, 8m, 11m, 3m), (12m, 8m, 12m, 6e28m));
        decimal before = cmf.Value;

        Assert.Throws<OverflowException>(() => cmf.Update(Make.Bar(12m, 8m, 8m, 6e28m)));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(before, cmf.Value);

        // The refused bar is in neither window, so 6e28 bought and 1e28 sold are what is left: 5/7.
        cmf.Update(Make.Bar(12m, 8m, 8m, 1e28m));
        Check.Close(5m / 7m, cmf.Value);
    }

    [Fact]
    public void It_refuses_what_has_no_range_or_no_volume()
    {
        ChaikinMoneyFlow cmf = new(2);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m)));
        Assert.False(cmf.HasInputs);
    }

    [Fact]
    public void Reset_forgets_a_partly_filled_window()
    {
        ChaikinMoneyFlow cmf = Fed(2, (12m, 8m, 8m, 100m));

        cmf.Reset();
        Assert.False(cmf.HasInputs);

        cmf.Update(Make.Bar(12m, 8m, 11m, 3m));
        Assert.False(cmf.IsInitialized);
        cmf.Update(Make.Bar(12m, 8m, 8m, 1m));
        Assert.Equal(0.125m, cmf.Value);
    }

    private static ChaikinMoneyFlow Fed(int period, params (decimal High, decimal Low, decimal Close, decimal Volume)[] bars)
    {
        ChaikinMoneyFlow cmf = new(period);
        foreach ((decimal high, decimal low, decimal close, decimal volume) in bars)
        {
            cmf.Update(Make.Bar(high, low, close, volume));
        }

        return cmf;
    }
}
