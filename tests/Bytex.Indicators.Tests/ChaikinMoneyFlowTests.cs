using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class ChaikinMoneyFlowTests
{
    [Fact]
    public void Matches_hand_calculated_values_and_initializes_on_bar_period()
    {
        // Period = 3
        // Bar 1: H=110, L=100, C=110, V=100 -> MFM = ((10)-(0))/10 = +1,   MFV = +100
        // Bar 2: H=110, L=100, C=105, V=200 -> MFM = ((5)-(5))/10  =  0,   MFV =    0
        // Bar 3: H=110, L=100, C=100, V=100 -> MFM = ((0)-(10))/10 = -1,   MFV = -100
        //   Window [1,2,3]: sum(MFV) = 0, sum(V) = 400 -> CMF = 0
        // Bar 4: H=120, L=100, C=115, V=400 -> MFM = ((15)-(5))/20 = +0.5, MFV = +200
        //   Window [2,3,4]: sum(MFV) = 0 - 100 + 200 = 100, sum(V) = 200 + 100 + 400 = 700 -> CMF = 1/7
        ChaikinMoneyFlow cmf = new(period: 3);

        cmf.Update(Make.Bar(open: 102m, high: 110m, low: 100m, close: 110m, volume: 100m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(open: 105m, high: 110m, low: 100m, close: 105m, volume: 200m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(open: 108m, high: 110m, low: 100m, close: 100m, volume: 100m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(open: 105m, high: 120m, low: 100m, close: 115m, volume: 400m));
        Check.Close(1m / 7m, cmf.Value);
    }

    [Fact]
    public void Matches_independent_from_scratch_reference_across_rolling_window()
    {
        (decimal H, decimal L, decimal C, decimal V)[] bars =
        [
            (105m, 95m, 103m, 120m),
            (108m, 100m, 101m, 80m),
            (104m, 104m, 104m, 50m),   // flat bar -> multiplier = 0
            (112m, 102m, 112m, 300m),  // close at high -> +1
            (115m, 105m, 105m, 150m),  // close at low -> -1
            (110m, 100m, 107.5m, 200m),
            (109m, 101m, 103m, 0m),    // zero volume bar
            (120m, 100m, 118m, 400m),
            (119m, 109m, 111m, 250m),
            (114m, 106m, 113m, 180m),
        ];

        const int period = 4;
        ChaikinMoneyFlow cmf = new(period);

        for (int i = 0; i < bars.Length; i++)
        {
            var b = bars[i];
            cmf.Update(Make.Bar(open: b.C, high: b.H, low: b.L, close: b.C, volume: b.V));

            if (i < period - 1)
            {
                Assert.False(cmf.IsInitialized);
                continue;
            }

            decimal mfvSum = 0m;
            decimal volSum = 0m;
            for (int k = i - period + 1; k <= i; k++)
            {
                var w = bars[k];
                decimal range = w.H - w.L;
                decimal mult = range == 0m ? 0m : ((w.C - w.L) - (w.H - w.C)) / range;
                mfvSum += mult * w.V;
                volSum += w.V;
            }

            decimal expected = volSum == 0m ? 0m : mfvSum / volSum;
            Assert.True(cmf.IsInitialized);
            Check.Close(expected, cmf.Value, because: $"CMF at bar {i}");
            Assert.InRange(cmf.Value, -1m, 1m);
        }
    }

    [Fact]
    public void Zero_volume_window_and_flat_bars_return_zero_without_dividing_by_zero()
    {
        ChaikinMoneyFlow cmf = new(period: 2);
        cmf.Update(Make.Bar(open: 100m, high: 110m, low: 90m, close: 110m, volume: 0m));
        cmf.Update(Make.Bar(open: 100m, high: 100m, low: 100m, close: 100m, volume: 0m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Refuses_inputs_without_bar_range_and_volume()
    {
        ChaikinMoneyFlow cmf = new(period: 5);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(bid: 99m, ask: 101m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(price: 100m, size: 1m)));
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        ChaikinMoneyFlow cmf = new(period: 2);
        var b1 = Make.Bar(open: 100m, high: 110m, low: 100m, close: 108m, volume: 50m);
        var b2 = Make.Bar(open: 108m, high: 112m, low: 104m, close: 110m, volume: 150m);

        cmf.Update(b1);
        cmf.Update(b2);
        decimal expected = cmf.Value;

        cmf.Reset();
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(b1);
        cmf.Update(b2);
        Assert.Equal(expected, cmf.Value);
    }
}
