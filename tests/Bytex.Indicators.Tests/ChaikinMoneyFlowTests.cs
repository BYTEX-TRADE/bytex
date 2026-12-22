using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Marc Chaikin's Money Flow:
//   MFM = ((close - low) - (high - close)) / (high - low)  (0 when high == low)
//   MFV = MFM * volume
//   CMF = sum(MFV, period) / sum(volume, period)           (0 when sum(volume) == 0)
public class ChaikinMoneyFlowTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 2
        // bar 1: H=12, L=8,  C=12, V=100 => MFM=+1.0,  MFV=+100
        // bar 2: H=12, L=8,  C=10, V=100 => MFM= 0.0,  MFV=   0 => CMF = (100 + 0) / 200 = +0.5
        // bar 3: H=12, L=8,  C=8,  V=300 => MFM=-1.0,  MFV=-300 => CMF = (0 - 300) / 400 = -0.75
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 100m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 10m, volume: 100m));
        Assert.True(cmf.IsInitialized);
        Check.Close(0.5m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 300m));
        Check.Close(-0.75m, cmf.Value);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(20)]
    [InlineData(1)]
    public void Matches_independent_naive_reference_on_shared_series(int period)
    {
        ChaikinMoneyFlow cmf = new(period);
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
            if (i < period - 1)
            {
                Assert.False(cmf.IsInitialized, $"should not be initialized at index {i}");
                continue;
            }

            Assert.True(cmf.IsInitialized);
            decimal sumMfv = 0m;
            decimal sumVol = 0m;
            for (int j = i - period + 1; j <= i; j++)
            {
                Ohlcv b = Series.Bars[j];
                decimal range = b.High - b.Low;
                decimal mfm = range == 0m ? 0m : ((b.Close - b.Low) - (b.High - b.Close)) / range;
                sumMfv += mfm * b.Volume;
                sumVol += b.Volume;
            }

            decimal expected = sumVol == 0m ? 0m : sumMfv / sumVol;
            Check.Close(expected, cmf.Value, because: $"period={period}, index={i}");
        }
    }

    [Fact]
    public void Zero_volume_or_flat_bars_return_zero_instead_of_dividing_by_zero()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 100m, low: 100m, close: 100m, volume: 0m));
        cmf.Update(Make.Bar(high: 100m, low: 100m, close: 100m, volume: 0m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Refuses_inputs_without_bar_ohlcv_and_volume()
    {
        ChaikinMoneyFlow cmf = new(5);
        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(99m, 101m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(100m)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period));
    }

    [Fact]
    public void Reset_forgets_previous_window_volumes()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 500m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 12m, volume: 500m));
        Check.Close(1m, cmf.Value);

        cmf.Reset();
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 100m));
        cmf.Update(Make.Bar(high: 12m, low: 8m, close: 8m, volume: 100m));
        Check.Close(-1m, cmf.Value);
    }
}
