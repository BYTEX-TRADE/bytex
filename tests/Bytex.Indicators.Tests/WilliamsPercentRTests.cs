using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class WilliamsPercentRTests
{
    [Fact]
    public void Close_at_period_high_reads_zero_and_close_at_period_low_reads_minus_hundred()
    {
        WilliamsPercentR willr = new(3);

        willr.Update(Make.Bar(high: 110m, low: 100m, close: 105m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(high: 115m, low: 102m, close: 112m));
        Assert.False(willr.IsInitialized);

        // Window highs [110, 115, 120] -> max 120; lows [100, 102, 104] -> min 100; close 120 -> 0.
        willr.Update(Make.Bar(high: 120m, low: 104m, close: 120m));
        Assert.True(willr.IsInitialized);
        Check.Close(0m, willr.Value);

        // Window highs [115, 120, 118] -> max 120; lows [102, 104, 100] -> min 100; close 100 -> -100.
        willr.Update(Make.Bar(high: 118m, low: 100m, close: 100m));
        Check.Close(-100m, willr.Value);

        // Window highs [120, 118, 116] -> max 120; lows [104, 100, 102] -> min 100; close 115 -> (120-115)/20 * -100 = -25.
        willr.Update(Make.Bar(high: 116m, low: 102m, close: 115m));
        Check.Close(-25m, willr.Value);
    }

    [Fact]
    public void Old_extremes_fall_out_of_the_rolling_window()
    {
        WilliamsPercentR willr = new(2);

        willr.Update(high: 200m, low: 100m, close: 150m);
        willr.Update(high: 110m, low: 100m, close: 110m);
        // Window is [200, 110] high and [100, 100] low -> (200 - 110) / 100 * -100 = -90.
        Check.Close(-90m, willr.Value);

        // Next bar evicts the 200 high: window highs [110, 110], lows [100, 100], close 110 -> 0.
        willr.Update(high: 110m, low: 100m, close: 110m);
        Check.Close(0m, willr.Value);
    }

    [Fact]
    public void A_flat_window_reports_the_neutral_midpoint()
    {
        WilliamsPercentR willr = new(3);

        willr.UpdateRaw(100m);
        willr.UpdateRaw(100m);
        willr.UpdateRaw(100m);

        Assert.True(willr.IsInitialized);
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void Williams_percent_R_matches_inverted_Stochastics_K_on_the_same_bars()
    {
        WilliamsPercentR willr = new(5);
        Stochastics stoch = new(kPeriod: 5, dPeriod: 1);

        foreach (Ohlcv bar in Series.Bars)
        {
            willr.Update(Make.Bar(bar));
            stoch.Update(Make.Bar(bar));

            if (willr.IsInitialized && stoch.IsInitialized)
            {
                Check.Close(stoch.ValueK - 100m, willr.Value);
            }
        }
    }

    [Fact]
    public void Reset_clears_the_window_and_replays_identically()
    {
        WilliamsPercentR willr = new(4);
        foreach (Ohlcv bar in Series.Bars.Take(10))
        {
            willr.Update(Make.Bar(bar));
        }

        decimal expected = willr.Value;
        Assert.True(willr.IsInitialized);

        willr.Reset();
        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        foreach (Ohlcv bar in Series.Bars.Take(10))
        {
            willr.Update(Make.Bar(bar));
        }

        Check.Close(expected, willr.Value);
    }
}
