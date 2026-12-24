using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin Money Flow (Marc Chaikin):
//   MFM_i = ((Close_i - Low_i) - (High_i - Close_i)) / (High_i - Low_i), or 0 when High_i == Low_i
//   MFV_i = MFM_i * Volume_i
//   CMF   = sum(MFV_i) / sum(Volume_i) over the last N bars (0 when sum(Volume_i) == 0).
// Every expected value below is computed independently from the textbook formula above.
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void It_matches_hand_computed_values_across_a_rolling_window()
    {
        ChaikinMoneyFlow cmf = new(3);

        // Bar 1: H=12, L=8, C=12 (at high -> MFM = +1.0), V=100 -> MFV = +100
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 100m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // Bar 2: H=14, L=10, C=11 (25% from low -> MFM = (1 - 3) / 4 = -0.5), V=200 -> MFV = -100
        cmf.Update(Make.Bar(high: 14m, low: 10m, close: 11m, volume: 200m));
        Assert.False(cmf.IsInitialized);

        // Bar 3: H=20, L=10, C=17.5 (75% from low -> MFM = (7.5 - 2.5) / 10 = +0.5), V=300 -> MFV = +150
        // Window [1..3]: sum(MFV) = 100 - 100 + 150 = 150; sum(V) = 600 -> CMF = 150 / 600 = 0.25
        cmf.Update(Make.Bar(high: 20m, low: 10m, close: 17.5m, volume: 300m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.25m, cmf.Value);

        // Bar 4: H=16, L=12, C=12 (at low -> MFM = -1.0), V=500 -> MFV = -500
        // Window [2..4]: sum(MFV) = -100 + 150 - 500 = -450; sum(V) = 200 + 300 + 500 = 1000 -> CMF = -0.45
        cmf.Update(Make.Bar(high: 16m, low: 12m, close: 12m, volume: 500m));
        Assert.Equal(-0.45m, cmf.Value);

        // Bar 5: H=15, L=15, C=15 (flat bar -> MFM = 0), V=200 -> MFV = 0
        // Window [3..5]: sum(MFV) = 150 - 500 + 0 = -350; sum(V) = 300 + 500 + 200 = 1000 -> CMF = -0.35
        cmf.Update(Make.Bar(high: 15m, low: 15m, close: 15m, volume: 200m));
        Assert.Equal(-0.35m, cmf.Value);
    }

    [Fact]
    public void It_agrees_with_an_independent_reference_across_the_shared_bar_series()
    {
        const int period = 5;
        ChaikinMoneyFlow cmf = new(period);
        List<(decimal High, decimal Low, decimal Close, decimal Volume)> seen = [];

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            (_, decimal high, decimal low, decimal close, decimal volume) = Series.Bars[i];
            seen.Add((high, low, close, volume));
            cmf.Update(Make.Bar(Series.Bars[i]));

            if (seen.Count < period)
            {
                Assert.False(cmf.IsInitialized);
                continue;
            }

            Assert.True(cmf.IsInitialized);
            decimal expected = ReferenceCmf(seen.Skip(seen.Count - period));
            Check.Close(expected, cmf.Value, 0.000000000001m);
        }
    }

    [Fact]
    public void Closing_at_every_high_gives_plus_one_and_every_low_gives_minus_one()
    {
        ChaikinMoneyFlow bullish = new(3);
        ChaikinMoneyFlow bearish = new(3);

        for (int i = 0; i < 3; i++)
        {
            bullish.Update(high: 110m + i, low: 100m + i, close: 110m + i, volume: 50m + i * 10m);
            bearish.Update(high: 110m + i, low: 100m + i, close: 100m + i, volume: 50m + i * 10m);
        }

        Assert.Equal(1m, bullish.Value);
        Assert.Equal(-1m, bearish.Value);
    }

    [Fact]
    public void A_window_with_zero_total_volume_reports_zero_instead_of_dividing_by_zero()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 0m));
        cmf.Update(Make.Bar(high: 15m, low: 10m, close: 10m, volume: 0m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void A_period_of_one_initializes_on_the_first_bar_and_equals_that_bars_multiplier()
    {
        ChaikinMoneyFlow cmf = new(1);

        // H=20, L=10, C=12 -> MFM = (2 - 8) / 10 = -0.6
        cmf.Update(Make.Bar(high: 20m, low: 10m, close: 12m, volume: 42m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(-0.6m, cmf.Value);
    }

    [Fact]
    public void It_refuses_inputs_without_bar_range_and_volume()
    {
        ChaikinMoneyFlow cmf = new(5);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(99m, 101m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(100m)));
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        ChaikinMoneyFlow cmf = new(3);

        cmf.Update(Make.Bar(12m, 8m, 12m, 100m));
        cmf.Update(Make.Bar(14m, 10m, 11m, 200m));
        cmf.Update(Make.Bar(20m, 10m, 17.5m, 300m));
        decimal firstValue = cmf.Value;

        cmf.Reset();

        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 12m, 100m));
        cmf.Update(Make.Bar(14m, 10m, 11m, 200m));
        cmf.Update(Make.Bar(20m, 10m, 17.5m, 300m));
        Assert.Equal(firstValue, cmf.Value);
    }

    private static decimal ReferenceCmf(IEnumerable<(decimal High, decimal Low, decimal Close, decimal Volume)> window)
    {
        decimal mfvSum = 0m;
        decimal volSum = 0m;
        foreach ((decimal h, decimal l, decimal c, decimal v) in window)
        {
            decimal range = h - l;
            decimal mfm = range == 0m ? 0m : (2m * c - h - l) / range;
            mfvSum += mfm * v;
            volSum += v;
        }

        return volSum == 0m ? 0m : mfvSum / volSum;
    }
}
