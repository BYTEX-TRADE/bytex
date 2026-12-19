using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// The Vortex Indicator: positive movement is abs(high - previous low), negative movement is abs(low - previous high),
// and each line is its movement summed over the period divided by the summed true range over the same period.
// The true range includes the previous close. The first bar only supplies that previous high, low and close, so the
// first ratio appears period + 1 bars in. A window whose summed true range is zero reports zero rather than dividing.
public class VortexIndicatorTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period 2, bars (high, low, close): (10, 8, 9), (12, 9, 11), (13, 10, 12)
        // transition 2: +VM |12-8| = 4, -VM |9-10| = 1, TR max(3, |12-9| = 3, |9-9| = 0) = 3
        // transition 3: +VM |13-9| = 4, -VM |10-12| = 2, TR max(3, |13-11| = 2, |10-11| = 1) = 3
        // sums: +VM 8, -VM 3, TR 6 -> VI+ 8/6, VI- 3/6
        VortexIndicator vortex = new(2);
        vortex.Update(high: 10m, low: 8m, close: 9m);
        vortex.Update(high: 12m, low: 9m, close: 11m);
        Assert.False(vortex.IsInitialized);

        vortex.Update(high: 13m, low: 10m, close: 12m);
        Check.Close(8m / 6m, vortex.PlusVi);
        Check.Close(3m / 6m, vortex.MinusVi);
        Assert.True(vortex.IsInitialized);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    public void Values_match_an_independent_reference_on_the_bar_series(int period)
    {
        (decimal?[] plus, decimal?[] minus) = Reference.Vortex(Series.Bars, period);
        VortexIndicator vortex = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(plus[i].HasValue, vortex.IsInitialized);
            if (plus[i] is { } expectedPlus)
            {
                Check.Close(expectedPlus, vortex.PlusVi, because: $"VI+, index {i}");
                Check.Close(minus[i]!.Value, vortex.MinusVi, because: $"VI-, index {i}");
            }
        }
    }

    [Fact]
    public void A_window_with_zero_true_range_reports_zero_rather_than_dividing_by_it()
    {
        VortexIndicator vortex = new(2);
        vortex.Update(high: 10m, low: 10m, close: 10m);
        vortex.Update(high: 10m, low: 10m, close: 10m);
        vortex.Update(high: 10m, low: 10m, close: 10m);

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.PlusVi);
        Assert.Equal(0m, vortex.MinusVi);
    }

    [Fact]
    public void Refuses_a_single_value_a_quote_and_a_trade()
    {
        VortexIndicator vortex = new();
        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(1m));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Quote(bid: 99m, ask: 101m)));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Trade(1m)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period));
    }

    [Fact]
    public void Reset_clears_the_windows_and_the_ratios()
    {
        VortexIndicator vortex = new(2);
        vortex.Update(high: 10m, low: 8m, close: 9m);
        vortex.Update(high: 12m, low: 9m, close: 11m);
        vortex.Update(high: 13m, low: 10m, close: 12m);
        Assert.True(vortex.IsInitialized);

        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.PlusVi);
        Assert.Equal(0m, vortex.MinusVi);
    }
}
