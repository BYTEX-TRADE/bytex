using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class ChaikinMoneyFlowTests
{
    [Fact]
    public void Matches_hand_computed_values_across_rolling_window()
    {
        // Period = 3
        // Bar 1: H=12, L=8,  C=12, V=100 -> MFM = ((12-8)-(12-12))/4 = +1.0,  MFV = +100
        // Bar 2: H=10, L=6,  C=6,  V=200 -> MFM = ((6-6)-(10-6))/4   = -1.0,  MFV = -200
        // Bar 3: H=14, L=10, C=13, V=100 -> MFM = ((13-10)-(14-13))/4= +0.5,  MFV = +50
        //   Window [1,2,3]: sum(MFV) = -50, sum(V) = 400 -> CMF = -50/400 = -0.125
        // Bar 4: H=15, L=11, C=13, V=300 -> MFM = ((13-11)-(15-13))/4=  0.0,  MFV = 0
        //   Window [2,3,4]: sum(MFV) = -150, sum(V) = 600 -> CMF = -150/600 = -0.25
        // Bar 5: H=20, L=10, C=20, V=400 -> MFM = +1.0, MFV = +400
        //   Window [3,4,5]: sum(MFV) = +450, sum(V) = 800 -> CMF = +450/800 = +0.5625
        ChaikinMoneyFlow cmf = new(3);

        cmf.Update(Make.Bar(12m, 8m, 12m, 100m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(10m, 6m, 6m, 200m));
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(14m, 10m, 13m, 100m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(-0.125m, cmf.Value);

        cmf.Update(Make.Bar(15m, 11m, 13m, 300m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(-0.25m, cmf.Value);

        cmf.Update(Make.Bar(20m, 10m, 20m, 400m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.5625m, cmf.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(20)]
    public void Matches_independent_reference_implementation_on_shared_series(int period)
    {
        ChaikinMoneyFlow cmf = new(period);
        Queue<(decimal Mfv, decimal Volume)> window = new();

        foreach (Ohlcv bar in Series.Bars)
        {
            cmf.Update(Make.Bar(bar));

            decimal range = bar.High - bar.Low;
            decimal mfm = range == 0m ? 0m : ((bar.Close - bar.Low) - (bar.High - bar.Close)) / range;
            window.Enqueue((mfm * bar.Volume, bar.Volume));
            if (window.Count > period)
            {
                window.Dequeue();
            }

            if (window.Count < period)
            {
                Assert.False(cmf.IsInitialized);
                Assert.Equal(0m, cmf.Value);
            }
            else
            {
                decimal sumMfv = window.Sum(x => x.Mfv);
                decimal sumVol = window.Sum(x => x.Volume);
                decimal expected = sumVol == 0m ? 0m : sumMfv / sumVol;

                Assert.True(cmf.IsInitialized);
                Check.Close(expected, cmf.Value);
                Assert.InRange(cmf.Value, -1m, 1m);
            }
        }
    }

    [Fact]
    public void Flat_bars_and_zero_volume_produce_zero_without_throwing()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(100m, 100m, 100m, 0m));
        cmf.Update(Make.Bar(100m, 100m, 100m, 0m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // Flat bar with positive volume contributes 0 money flow volume.
        cmf.Update(Make.Bar(100m, 100m, 100m, 50m));
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Refuses_non_bar_inputs()
    {
        ChaikinMoneyFlow cmf = new(5);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(99m, 101m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(100m, 10m)));
    }

    [Fact]
    public void Reset_clears_state_and_replays_identically()
    {
        ChaikinMoneyFlow cmf = new(4);
        List<decimal> first = [];

        foreach (Ohlcv bar in Series.Bars.Take(10))
        {
            cmf.Update(Make.Bar(bar));
            first.Add(cmf.Value);
        }

        cmf.Reset();
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        List<decimal> second = [];
        foreach (Ohlcv bar in Series.Bars.Take(10))
        {
            cmf.Update(Make.Bar(bar));
            second.Add(cmf.Value);
        }

        Assert.Equal(first, second);
    }
}
