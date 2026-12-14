using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex convention used by this engine: the first bar has no predecessor, so its movements are zero and its true
// range is high − low; both lines are reported once the window holds `period` bars.
public class VortexIndicatorTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        VortexIndicator vortex = new(period: 2);

        // 10/8/9: no predecessor, true range 2, both movements 0.
        vortex.Update(10m, 8m, 9m);
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);

        // 12/9/11: true range max(3, |12-9|, |9-9|) = 3, up |12-8| = 4, down |9-10| = 1.
        // Window holds true range 2+3 = 5, up 0+4 = 4, down 0+1 = 1, so VI+ = 0.8 and VI- = 0.2.
        vortex.Update(12m, 9m, 11m);
        Assert.True(vortex.IsInitialized);
        Check.Close(0.8m, vortex.ViPlus);
        Check.Close(0.2m, vortex.ViMinus);

        // 11/9/10: true range max(2, |11-11|, |9-11|) = 2, up |11-9| = 2, down |9-12| = 3.
        // Window holds 3+2 = 5, 4+2 = 6, 1+3 = 4, so VI+ = 1.2 and VI- = 0.8.
        vortex.Update(11m, 9m, 10m);
        Check.Close(1.2m, vortex.ViPlus);
        Check.Close(0.8m, vortex.ViMinus);
    }

    [Fact]
    public void A_flat_bar_sum_to_zero_reports_zero_instead_of_dividing_by_it()
    {
        VortexIndicator vortex = new(period: 2);

        vortex.Update(10m, 10m, 10m);
        vortex.Update(10m, 10m, 10m);

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);
    }

    [Fact]
    public void A_single_price_is_a_bar_with_no_range()
    {
        VortexIndicator vortex = new(period: 1);

        vortex.UpdateRaw(10m);
        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);
    }

    [Fact]
    public void A_rising_market_keeps_the_positive_line_above_the_negative_one()
    {
        VortexIndicator vortex = new(period: 3);

        for (int i = 0; i < 10; i++)
        {
            decimal close = 100m + i;
            vortex.Update(close + 1m, close - 1m, close);
        }

        Assert.True(vortex.IsInitialized);
        Assert.True(vortex.ViPlus > vortex.ViMinus);
    }

    [Fact]
    public void A_falling_market_turns_it_the_other_way()
    {
        VortexIndicator vortex = new(period: 3);

        for (int i = 10; i > 0; i--)
        {
            decimal close = 100m + i;
            vortex.Update(close + 1m, close - 1m, close);
        }

        Assert.True(vortex.IsInitialized);
        Assert.True(vortex.ViMinus > vortex.ViPlus);
    }

    [Fact]
    public void Reset_puts_it_back_to_the_start()
    {
        VortexIndicator vortex = new(period: 2);
        vortex.Update(10m, 8m, 9m);
        vortex.Update(12m, 9m, 11m);
        Assert.True(vortex.IsInitialized);

        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.ViPlus);
        Assert.Equal(0m, vortex.ViMinus);
    }

    [Fact]
    public void The_name_carries_the_period()
    {
        Assert.Equal("VORTEX(14)", new VortexIndicator().Name);
        Assert.Equal("VORTEX(5)", new VortexIndicator(5).Name);
    }
}