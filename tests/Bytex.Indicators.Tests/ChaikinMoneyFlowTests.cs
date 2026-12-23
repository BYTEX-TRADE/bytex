using System.Globalization;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

/// <summary>
/// CMF = sum(volume * (2 * close - high - low) / (high - low)) / sum(volume) over the last N bars.
/// </summary>
public sealed class ChaikinMoneyFlowTests
{
    // By hand: (12, 8, 11) closes at (22 - 20) / 4 = 0.5 of its range, times 3 = 1.5. (12, 8, 8) closes on the low: -1.
    // (1.5 - 1) / 4 = 0.125. The third bar closes on the high, +4, and evicts the first: (-1 + 4) / 5 = 0.6.
    [Fact]
    public void Volume_is_signed_by_where_the_bar_closed_and_divided_by_all_of_it()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 4m));
        Assert.Equal(0.6m, cmf.Value);
    }

    // Rational arithmetic outside the engine (Python fractions.Fraction), rounded once at the 28th decimal.
    [Theory]
    [InlineData(5, 4, "0.1483307575896514957057552183")]
    [InlineData(5, 5, "0.2579422021844289010393979521")]
    [InlineData(5, 25, "-0.6201059224604394501561398548")]
    [InlineData(5, 39, "0.6085580299088960601849069300")]
    [InlineData(20, 19, "-0.0440299899663596077954093357")]
    [InlineData(20, 20, "-0.1150952964936676776563218488")]
    [InlineData(20, 25, "-0.2976199065072083205744089061")]
    [InlineData(20, 39, "-0.0491833429327975212544145550")]
    public void Values_match_exact_rational_arithmetic(int period, int index, string expected)
    {
        ChaikinMoneyFlow cmf = new(period);
        for (int i = 0; i <= index; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
        }

        Check.Close(decimal.Parse(expected, CultureInfo.InvariantCulture), cmf.Value, 0.0000000000000000000000001m);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(20)]
    [InlineData(40)]
    public void Every_bar_equals_the_window_worked_out_from_scratch(int period)
    {
        ChaikinMoneyFlow cmf = new(period);
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(i >= period - 1, cmf.IsInitialized);
            if (!cmf.IsInitialized)
            {
                continue;
            }

            // The other textbook spelling, ((close - low) - (high - close)), in binary floating point.
            Ohlcv[] window = Series.Bars[(i - period + 1)..(i + 1)];
            double flow = window.Sum(b => (double)b.Volume * (((double)b.Close - (double)b.Low) - ((double)b.High - (double)b.Close)) / ((double)b.High - (double)b.Low));
            double volume = window.Sum(b => (double)b.Volume);
            Check.Close((decimal)(flow / volume), cmf.Value, 0.000000000001m, $"period {period}, bar {i}");
        }
    }

    [Fact]
    public void A_bar_without_a_range_dilutes_the_flow_but_does_not_sign_it()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 1m));   // +1
        cmf.Update(Make.Bar(12m, 12m, 12m, volume: 3m));  // no range: 0, and three lots in the total
        Assert.Equal(0.25m, cmf.Value);
    }

    [Fact]
    public void A_window_in_which_nothing_traded_reads_zero_and_recovers()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 5m));
        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 0m));
        Assert.Equal(1m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 12m, volume: 0m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 2m));
        Assert.Equal(-1m, cmf.Value);
    }

    // The large bar's flow is a third of its volume, which decimal cannot hold. A plain running total that
    // subtracts it later keeps what rounding left; the window after it must be exactly what the small bars alone give.
    [Fact]
    public void A_large_bar_leaves_nothing_behind_once_it_is_out_of_the_window()
    {
        ChaikinMoneyFlow seen = new(3);
        ChaikinMoneyFlow fresh = new(3);
        seen.Update(Make.Bar(3m, 0m, 2m, volume: 10_000_000_000_000m));
        foreach (decimal close in new[] { 1m, 2m, 1m })
        {
            seen.Update(Make.Bar(3m, 0m, close, volume: 0.001m));
            fresh.Update(Make.Bar(3m, 0m, close, volume: 0.001m));
        }

        Assert.Equal(fresh.Value, seen.Value);
    }

    [Fact]
    public void Closes_on_the_extremes_are_the_ends_of_the_scale()
    {
        ChaikinMoneyFlow cmf = new(3);
        foreach (decimal volume in new[] { 0.007m, 123.456m, 98765.432m })
        {
            cmf.Update(Make.Bar(7.7777m, 1.1111m, 7.7777m, volume));
        }

        Assert.Equal(1m, cmf.Value);
        foreach (decimal volume in new[] { 0.007m, 123.456m, 98765.432m })
        {
            cmf.Update(Make.Bar(7.7777m, 1.1111m, 1.1111m, volume));
        }

        Assert.Equal(-1m, cmf.Value);
    }

    [Fact]
    public void What_carries_no_range_or_volume_is_refused()
    {
        ChaikinMoneyFlow cmf = new(2);
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m)));
        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.False(cmf.HasInputs);
    }

    [Fact]
    public void The_factory_builds_it_by_name_with_the_usual_period()
    {
        BuiltinIndicatorFactory factory = new();
        Assert.Equal(20, Assert.IsType<ChaikinMoneyFlow>(factory.Create("CMF", new Dictionary<string, string>())).Period);
        Assert.Equal(7, Assert.IsType<ChaikinMoneyFlow>(factory.Create("CMF", new Dictionary<string, string> { ["period"] = "7" })).Period);
    }
}
