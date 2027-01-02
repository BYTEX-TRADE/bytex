using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin money flow, worked from the definition rather than from a run of the code:
//   multiplier = ((close - low) - (high - close)) / (high - low)
//   CMF        = sum(multiplier * volume) / sum(volume)   over the period
// Every expected value below is that arithmetic done by hand (fractions cross-checked
// with exact rational arithmetic), so a wrong sign, a missing volume weight or an
// off-by-one window fails here instead of being baked into the expectation.
public class ChaikinMoneyFlowTests
{
    // Period 3. Bar by bar (high, low, close, volume):
    //   (10, 8, 9, 100):   multiplier ((9-8) - (10-9)) / 2 = 0      -> flow 0
    //   (12, 10, 12, 200): multiplier ((12-10) - (12-12)) / 2 = +1  -> flow +200
    //   (11, 9, 9, 50):    multiplier ((9-9) - (11-9)) / 2 = -1     -> flow -50
    //   (10, 10, 10, 300): no range, multiplier 0                    -> flow 0
    //   (14, 10, 13, 10):  multiplier ((13-10) - (14-13)) / 4 = 1/2 -> flow +5
    // Windows of three:
    //   bars 1-3: (0 + 200 - 50) / (100 + 200 + 50) = 150/350 = 3/7
    //   bars 2-4: (200 - 50 + 0) / (200 + 50 + 300) = 150/550 = 3/11
    //   bars 3-5: (-50 + 0 + 5) / (50 + 300 + 10)   = -45/360 = -1/8
    [Fact]
    public void It_is_the_volume_weighted_average_of_where_closes_sat_in_their_ranges()
    {
        ChaikinMoneyFlow cmf = new(3);

        cmf.Update(Make.Bar(10m, 8m, 9m, volume: 100m));
        cmf.Update(Make.Bar(12m, 10m, 12m, volume: 200m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(11m, 9m, 9m, volume: 50m));
        Assert.True(cmf.IsInitialized);
        Check.Close(3m / 7m, cmf.Value);

        cmf.Update(Make.Bar(10m, 10m, 10m, volume: 300m));
        Check.Close(3m / 11m, cmf.Value);

        cmf.Update(Make.Bar(14m, 10m, 13m, volume: 10m));
        Assert.Equal(-0.125m, cmf.Value);
    }

    // A longer series whose multipliers are not whole numbers, period 3:
    //   (105, 95, 102, 1000): ((102-95) - (105-102)) / 10 = 2/5   -> flow +400
    //   (108, 100, 101, 800): ((101-100) - (108-101)) / 8 = -3/4  -> flow -600
    //   (110, 102, 109, 1200): ((109-102) - (110-109)) / 8 = 3/4  -> flow +900
    //   (109, 101, 103, 600): ((103-101) - (109-103)) / 8 = -1/2  -> flow -300
    //   (112, 104, 111, 900): ((111-104) - (112-111)) / 8 = 3/4   -> flow +675
    //   (115, 107, 108, 700): ((108-107) - (115-108)) / 8 = -3/4  -> flow -525
    // Windows of three:
    //   (400 - 600 + 900) / 3000  = 700/3000  = 7/30
    //   (-600 + 900 - 300) / 2600 = 0
    //   (900 - 300 + 675) / 2700  = 1275/2700 = 17/36
    //   (-300 + 675 - 525) / 2200 = -150/2200 = -3/44
    [Fact]
    public void Fractional_multipliers_average_exactly_as_the_fractions_say()
    {
        ChaikinMoneyFlow cmf = new(3);
        (decimal High, decimal Low, decimal Close, decimal Volume)[] bars =
        [
            (105m, 95m, 102m, 1000m),
            (108m, 100m, 101m, 800m),
            (110m, 102m, 109m, 1200m),
            (109m, 101m, 103m, 600m),
            (112m, 104m, 111m, 900m),
            (115m, 107m, 108m, 700m),
        ];
        decimal[] expected = [7m / 30m, 0m, 17m / 36m, -3m / 44m];

        for (int i = 0; i < bars.Length; i++)
        {
            cmf.Update(Make.Bar(bars[i].High, bars[i].Low, bars[i].Close, bars[i].Volume));
            if (i >= 2)
            {
                Assert.True(cmf.IsInitialized);
                Check.Close(expected[i - 2], cmf.Value);
            }
        }
    }

    [Fact]
    public void Closes_on_the_high_read_plus_one_and_closes_on_the_low_read_minus_one()
    {
        ChaikinMoneyFlow onHigh = new(2);
        onHigh.Update(Make.Bar(10m, 8m, 10m, volume: 5m));
        onHigh.Update(Make.Bar(20m, 10m, 20m, volume: 7m));
        Assert.Equal(1m, onHigh.Value);

        ChaikinMoneyFlow onLow = new(2);
        onLow.Update(Make.Bar(10m, 8m, 8m, volume: 5m));
        onLow.Update(Make.Bar(20m, 10m, 10m, volume: 7m));
        Assert.Equal(-1m, onLow.Value);

        // Mid-range closes are neutral however much traded: multiplier 0 on both bars.
        ChaikinMoneyFlow inMiddle = new(2);
        inMiddle.Update(Make.Bar(10m, 8m, 9m, volume: 5m));
        inMiddle.Update(Make.Bar(20m, 10m, 15m, volume: 7m));
        Assert.True(inMiddle.IsInitialized);
        Assert.Equal(0m, inMiddle.Value);
    }

    [Fact]
    public void Volume_decides_the_weight_not_the_bar_count()
    {
        // Multipliers +1 and -1 would average to zero unweighted; with volumes 1 and 3
        // the reading is (1*1 + -1*3) / (1 + 3) = -1/2.
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(10m, 8m, 10m, volume: 1m));
        cmf.Update(Make.Bar(10m, 8m, 8m, volume: 3m));

        Assert.Equal(-0.5m, cmf.Value);
    }

    [Fact]
    public void A_flat_bar_counts_its_volume_but_no_flow()
    {
        // Close on the high with volume 1 (flow +1), then a bar with no range and volume 3
        // (flow 0): (1 + 0) / (1 + 3) = 1/4, not 1 and not a division by the zero range.
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(10m, 8m, 10m, volume: 1m));
        cmf.Update(Make.Bar(9m, 9m, 9m, volume: 3m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.25m, cmf.Value);
    }

    [Fact]
    public void A_window_in_which_nothing_traded_is_not_a_balanced_market()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(10m, 8m, 10m, volume: 0m));
        cmf.Update(Make.Bar(10m, 8m, 8m, volume: 0m));

        // Full, but there is no flow to average: not ready, and no invented reading.
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // One traded bar is enough: window (0 volume, close on high with volume 10) is +1.
        cmf.Update(Make.Bar(10m, 8m, 10m, volume: 10m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(1m, cmf.Value);

        // And when that volume leaves the window the indicator stops calling itself ready
        // rather than freezing on the last reading.
        cmf.Update(Make.Bar(10m, 8m, 10m, volume: 0m));
        Assert.True(cmf.IsInitialized);
        cmf.Update(Make.Bar(10m, 8m, 10m, volume: 0m));
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void It_refuses_what_carries_no_range_or_no_volume()
    {
        ChaikinMoneyFlow cmf = new(2);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m)));
        Assert.False(cmf.HasInputs);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_refused_under_its_own_name(int period)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period));
        Assert.Equal("period", error.ParamName);
    }

    [Fact]
    public void The_default_period_is_the_conventional_twenty()
    {
        ChaikinMoneyFlow cmf = new();

        Assert.Equal(20, cmf.Period);
        Assert.Equal("CMF(20)", cmf.Name);
    }

    [Fact]
    public void After_Reset_a_replay_reproduces_the_first_run()
    {
        ChaikinMoneyFlow cmf = new(3);
        List<decimal> first = [];
        foreach (Ohlcv bar in Series.Bars)
        {
            cmf.Update(Make.Bar(bar));
            first.Add(cmf.Value);
        }

        cmf.Reset();
        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(first[i], cmf.Value);
        }
    }

    [Fact]
    public void On_real_shaped_bars_the_reading_stays_inside_its_range()
    {
        // Every close in the shared series lies inside its bar, so the volume-weighted
        // average of multipliers in [-1, 1] must stay in [-1, 1] once initialized.
        ChaikinMoneyFlow cmf = new(6);

        foreach (Ohlcv bar in Series.Bars)
        {
            cmf.Update(Make.Bar(bar));
            if (cmf.IsInitialized)
            {
                Assert.InRange(cmf.Value, -1m, 1m);
            }
        }

        Assert.True(cmf.IsInitialized);
    }
}
