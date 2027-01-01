using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Why: Chaikin money flow is volume-weighted closing pressure in a rolling window. Every expected value below is
// derived from the definition - each bar's ((close - low) - (high - close)) / (high - low) times its volume, summed
// over the period and divided by the window's volume - either worked out by hand in the comment above the test, or
// computed independently with exact rational arithmetic (Python's fractions.Fraction). None is taken from a run of
// the engine's code, and where a fraction does not terminate it is compared at 1e-24, eleven orders of magnitude
// tighter than the engine's own double-precision predecessors could ever agree to.
public class ChaikinMoneyFlowTests
{
    /// <summary>The most a 26-digit exact-rational literal, rounded to fit, can be off: 5e-27. A little margin on top covers the engine's per-bar rounding at 1e-28.</summary>
    private const decimal Exact = 1e-24m;

    /// <summary>
    /// Twelve bars with the cases the formula has to answer for: closes at the high, at the low and in between; a
    /// zero-range bar that still traded; a zero-range bar with no volume; and a bar with no volume but a range.
    /// </summary>
    private static readonly Ohlcv[] Crafted =
    [
        new(11m, 12m, 8m, 11m, 3m),     // ((11-8)-(12-11))/4 = +0.5, x3 = +1.5
        new(8m, 12m, 8m, 8m, 1m),       // ((8-8)-(12-8))/4 = -1,   x1 = -1
        new(10m, 10m, 6m, 10m, 2m),     // ((10-6)-(10-10))/4 = +1, x2 = +2
        new(9m, 9m, 9m, 9m, 4m),        // zero range: no signed volume; its 4 still traded
        new(9m, 9m, 9m, 9m, 0m),        // zero range and no volume
        new(11m, 15m, 10m, 11m, 5m),    // ((11-10)-(15-11))/5 = -0.6, x5 = -3
        new(13m, 14m, 10m, 13m, 0m),    // ((13-10)-(14-13))/4 = +0.5, x0 = 0
        new(19m, 20m, 12m, 19m, 7m),    // ((19-12)-(20-19))/8 = +0.75, x7 = +5.25
        new(12m, 18m, 11m, 12m, 2m),    // ((12-11)-(18-12))/7 = -5/7,  x2 = -10/7
        new(15m, 16m, 10m, 15m, 6m),    // ((15-10)-(16-15))/6 = +2/3,  x6 = +4
        new(9m, 13m, 9m, 9m, 1m),       // ((9-9)-(13-9))/4 = -1,      x1 = -1
        new(10m, 11m, 7m, 10m, 2m),     // ((10-7)-(11-10))/4 = +0.5,  x2 = +1
    ];

    [Fact]
    public void The_worked_example_of_the_definition_is_one_eighth()
    {
        // Period 2. Bar 1: ((11-8)-(12-11))/4 = 0.5, x3 = 1.5. Bar 2: ((8-8)-(12-8))/4 = -1, x1 = -1.
        // Signed volume 1.5 - 1 = 0.5 over volume 3 + 1 = 4 gives 0.125.
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized, "one bar is not a window of two");
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 1m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);
    }

    [Fact]
    public void A_close_at_the_high_is_one_at_the_low_minus_one_and_in_the_middle_zero()
    {
        // Three bars of the same range and volume, so the window is the bar's own multiplier.
        foreach ((decimal close, decimal expected) in new[] { (10m, 1m), (6m, -1m), (8m, 0m) })
        {
            ChaikinMoneyFlow cmf = new(3);
            for (int i = 0; i < 3; i++)
            {
                cmf.Update(Make.Bar(10m, 6m, close, volume: 2m));
            }

            Assert.True(cmf.IsInitialized);
            Assert.Equal(expected, cmf.Value);
        }
    }

    [Fact]
    public void Volume_weights_the_bars_that_closed_towards_the_low()
    {
        // Bar 1 closes at the high with volume 1 (+1); bar 2 closes at the low with volume 99 (-99).
        // (1 - 99) / 100 = -0.98: one heavy bar outweighs a light one.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(10m, 0m, 10m, volume: 1m));
        cmf.Update(Make.Bar(10m, 0m, 0m, volume: 99m));

        Assert.Equal(-0.98m, cmf.Value);
    }

    [Fact]
    public void A_zero_range_bar_adds_no_signed_volume_but_its_volume_still_counts()
    {
        // Bar 1 (12, 8, 11, 3) is +1.5. Bar 2 has high = low = 9: no upper or lower half to place the close in,
        // so its signed volume is 0, but its 4 traded and is part of the window's volume: 1.5 / (3 + 4) = 3/14.
        // Treating the bar as volume-less would instead read 1.5 / 3 = 0.5.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));
        cmf.Update(Make.Bar(9m, 9m, 9m, volume: 4m));

        Assert.True(cmf.IsInitialized);
        Check.Close(3m / 14m, cmf.Value, Exact);
    }

    [Fact]
    public void A_flat_window_reads_zero()
    {
        ChaikinMoneyFlow cmf = new(3);
        for (int i = 0; i < 3; i++)
        {
            cmf.Update(Make.Bar(5m, 5m, 5m, volume: 10m));
        }

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void A_zero_volume_window_reads_zero_and_stays_initialized()
    {
        // Nothing traded, so there is no buying or selling pressure to share: 0 rather than a division by nothing.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(10m, 8m, 9m, volume: 0m));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(10m, 8m, 9m, volume: 0m));

        Assert.True(cmf.IsInitialized, "a full window of zero-volume bars has been seen: the indicator is ready, reading zero");
        Assert.Equal(0m, cmf.Value);

        // The window keeps working once volume returns: (11, 8, 10, 5) is ((10-8)-(11-10))/3 = 1/3, x5 = 5/3;
        // the window's volume is 0 + 5 = 5, so (5/3) / 5 = 1/3.
        cmf.Update(Make.Bar(11m, 8m, 10m, volume: 5m));
        Check.Close(1m / 3m, cmf.Value, Exact);
    }

    [Fact]
    public void A_zero_volume_bar_inside_the_window_divides_by_the_volume_the_window_has()
    {
        // Period 2: bar 1 traded nothing; bar 2 (15, 10, 11, 5): ((11-10)-(15-11))/5 = -0.6, x5 = -3.
        // Window volume 0 + 5 = 5, so -3/5.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(10m, 8m, 9m, volume: 0m));
        cmf.Update(Make.Bar(15m, 10m, 11m, volume: 5m));

        Assert.Equal(-0.6m, cmf.Value);
    }

    [Fact]
    public void The_window_slides_so_the_oldest_bar_leaves()
    {
        // Period 2: 0.125, then (b2 + b3) = (-1 + 2) / (1 + 2) = 1/3, then (b3 + b4) = (2 - 8) / (2 + 8) = -0.6.
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));
        cmf.Update(Make.Bar(12m, 8m, 8m, volume: 1m));
        Assert.Equal(0.125m, cmf.Value);

        cmf.Update(Make.Bar(10m, 6m, 10m, volume: 2m));
        Check.Close(1m / 3m, cmf.Value, Exact);

        cmf.Update(Make.Bar(8m, 4m, 4m, volume: 8m));
        Assert.Equal(-0.6m, cmf.Value);
    }

    [Fact]
    public void Period_one_is_the_bars_own_money_flow_multiplier()
    {
        // ((8-7)-(10-8))/3 = -1/3. Volume cancels out of the window, leaving the multiplier itself.
        ChaikinMoneyFlow cmf = new(1);
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(10m, 7m, 8m, volume: 3m));

        Assert.True(cmf.IsInitialized);
        Check.Close(-1m / 3m, cmf.Value, Exact);
    }

    [Fact]
    public void A_bar_feeding_the_four_values_matches_the_bar_overload()
    {
        ChaikinMoneyFlow fromBars = new(4);
        ChaikinMoneyFlow fromValues = new(4);

        foreach (Ohlcv row in Crafted)
        {
            fromBars.Update(Make.Bar(row.High, row.Low, row.Close, row.Volume));
            fromValues.Update(row.High, row.Low, row.Close, row.Volume);

            Assert.Equal(fromBars.IsInitialized, fromValues.IsInitialized);
            Assert.Equal(fromBars.HasInputs, fromValues.HasInputs);
            Assert.Equal(fromBars.Value, fromValues.Value);
        }
    }

    // ----- Exact rational expectations (computed independently in Python with fractions.Fraction) -----

    // Period 3 over the twelve Crafted bars. The exact fractions, as Python's Fraction printed them:
    //   5/12, 1/7, 1/3, -1/3, -3/5, 3/16, 107/252, 73/140, 11/63, 4/9
    // written out to 28 places. The two leading nulls are the warm-up.
    private static readonly decimal[] CraftedPeriod3 =
    [
        0.4166666666666666666666666667m, 0.1428571428571428571428571429m, 0.3333333333333333333333333333m,
        -0.3333333333333333333333333333m, -0.6000000000000000000000000000m, 0.1875000000000000000000000000m,
        0.4246031746031746031746031746m, 0.5214285714285714285714285714m, 0.1746031746031746031746031746m,
        0.4444444444444444444444444444m,
    ];

    [Fact]
    public void Every_value_of_the_crafted_series_matches_exact_rational_arithmetic()
    {
        ChaikinMoneyFlow cmf = new(3);

        for (int i = 0; i < Crafted.Length; i++)
        {
            cmf.Update(Make.Bar(Crafted[i].High, Crafted[i].Low, Crafted[i].Close, Crafted[i].Volume));

            if (i < 2)
            {
                Assert.False(cmf.IsInitialized, $"bar {i}");
                Assert.Equal(0m, cmf.Value);
                continue;
            }

            Assert.True(cmf.IsInitialized, $"bar {i}");
            Check.Close(CraftedPeriod3[i - 2], cmf.Value, Exact, $"bar {i}");
        }
    }

    [Fact]
    public void The_crafted_series_also_agrees_with_a_from_scratch_reference_for_each_smaller_period()
    {
        foreach (int period in new[] { 1, 2, 3, 4, 5, 7, 12 })
        {
            decimal?[] expected = Reference.ChaikinMoneyFlow(Crafted, period);
            ChaikinMoneyFlow cmf = new(period);

            for (int i = 0; i < Crafted.Length; i++)
            {
                cmf.Update(Make.Bar(Crafted[i].High, Crafted[i].Low, Crafted[i].Close, Crafted[i].Volume));

                Assert.Equal(expected[i] is not null, cmf.IsInitialized);
                if (expected[i] is { } value)
                {
                    Check.Close(value, cmf.Value, Exact, $"period {period}, bar {i}");
                }
            }
        }
    }

    // Period 14 over the forty shared bars (Series.Bars), exact Fraction values to 26 places from bar 13 on.
    private static readonly decimal[] SeriesPeriod14 =
    [
        0.15320228332255860364445743m, 0.07894534459004137978586553m, 0.08419421252696468284495534m,
        0.07481852885531542152695134m, -0.00136252130426301573716915m, -0.02789381065214297172296287m,
        -0.12442969328606132454554926m, -0.19732192816730314719410794m, -0.25066934782803837311967900m,
        -0.31768709435086490232853432m, -0.38364031501403426170365561m, -0.46639784081069924973322673m,
        -0.52962477157970313887253049m, -0.49246489960282417597903396m, -0.40596513168272925383617382m,
        -0.38083534904903314372369205m, -0.35227118483198582204233312m, -0.34680550164199058607535425m,
        -0.30163576894429437111588031m, -0.28372884266743901633686385m, -0.30460905786129864596197265m,
        -0.18942711733179530481088272m, -0.01698884872262571084168125m, 0.06261764957073753394228548m,
        0.11599798807116449691131055m, 0.11239565950344315156448177m, 0.28052919797759597356266054m,
    ];

    [Fact]
    public void Thirty_bars_of_the_shared_series_match_exact_rational_arithmetic()
    {
        ChaikinMoneyFlow cmf = new(14);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));

            if (i < 13)
            {
                Assert.False(cmf.IsInitialized, $"bar {i}");
                continue;
            }

            Assert.True(cmf.IsInitialized, $"bar {i}");
            Check.Close(SeriesPeriod14[i - 13], cmf.Value, Exact, $"bar {i}");
        }
    }

    [Fact]
    public void A_from_scratch_reference_agrees_bar_for_bar_across_periods()
    {
        foreach (int period in new[] { 1, 2, 3, 5, 8, 10, 14, 20, 39, 40 })
        {
            decimal?[] expected = Reference.ChaikinMoneyFlow(Series.Bars, period);
            ChaikinMoneyFlow cmf = new(period);

            for (int i = 0; i < Series.Bars.Length; i++)
            {
                cmf.Update(Make.Bar(Series.Bars[i]));

                Assert.Equal(expected[i] is not null, cmf.IsInitialized);
                if (expected[i] is { } value)
                {
                    Check.Close(value, cmf.Value, Exact, $"period {period}, bar {i}");
                }
            }
        }
    }

    [Fact]
    public void A_period_longer_than_the_data_never_initializes()
    {
        ChaikinMoneyFlow cmf = new(Series.Bars.Length + 1);
        foreach (Ohlcv row in Series.Bars)
        {
            cmf.Update(Make.Bar(row));
            Assert.False(cmf.IsInitialized);
            Assert.Equal(0m, cmf.Value);
        }

        Assert.True(cmf.HasInputs);
        Assert.Equal(Series.Bars.Length + 1, cmf.Period);
    }

    [Fact]
    public void Values_stay_between_minus_one_and_one_when_the_close_lies_inside_the_bars_range()
    {
        foreach (int period in new[] { 1, 5, 14 })
        {
            ChaikinMoneyFlow cmf = new(period);
            foreach (Ohlcv row in Series.Bars)
            {
                cmf.Update(Make.Bar(row));
                if (cmf.IsInitialized)
                {
                    Assert.InRange(cmf.Value, -1m, 1m);
                }
            }
        }

        // And the extreme is actually reached: every bar closing at its high is all buying, at its low all selling.
        ChaikinMoneyFlow high = new(5);
        ChaikinMoneyFlow low = new(5);
        for (int i = 0; i < 5; i++)
        {
            high.Update(Make.Bar(20m + i, 10m, 20m + i, volume: 3m));
            low.Update(Make.Bar(20m + i, 10m, 10m, volume: 3m));
        }

        Assert.Equal(1m, high.Value);
        Assert.Equal(-1m, low.Value);
    }

    [Fact]
    public void Reset_returns_it_to_a_new_indicator_and_a_replay_reproduces_the_run()
    {
        ChaikinMoneyFlow cmf = new(3);
        List<(bool Initialized, decimal Value)> first = Run(cmf, Crafted);

        cmf.Reset();

        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        List<(bool Initialized, decimal Value)> second = Run(cmf, Crafted);

        Assert.Equal(first, second);
        Assert.True(second[^1].Initialized);
    }

    private static List<(bool Initialized, decimal Value)> Run(ChaikinMoneyFlow cmf, IReadOnlyList<Ohlcv> bars)
    {
        List<(bool, decimal)> states = [];
        foreach (Ohlcv row in bars)
        {
            cmf.Update(Make.Bar(row));
            states.Add((cmf.IsInitialized, cmf.Value));
        }

        return states;
    }

    // ----- What it refuses -----

    [Fact]
    public void It_refuses_a_single_value_a_quote_or_a_trade()
    {
        // The range and the volume are the whole of the indicator; none of these three carries both.
        ChaikinMoneyFlow cmf = new();

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m)));

        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void It_refuses_a_negative_volume()
    {
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(12m, 8m, 11m, volume: 3m));

        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => cmf.Update(12m, 8m, 11m, -1m));

        Assert.Equal("volume", error.ParamName);
        Assert.False(cmf.IsInitialized, "the refused bar was not counted");
        Assert.Equal(0m, cmf.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-25)]
    public void A_period_below_one_is_refused(int period)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period));

        Assert.Equal("period", error.ParamName);
    }

    [Fact]
    public void Its_name_carries_its_period()
    {
        Assert.Equal(20, ChaikinMoneyFlow.DefaultPeriod);
        Assert.Equal("CMF(20)", new ChaikinMoneyFlow().Name);
        Assert.Equal(20, new ChaikinMoneyFlow().Period);
        Assert.Equal("CMF(7)", new ChaikinMoneyFlow(7).Name);
        Assert.Equal("CMF(20)", new ChaikinMoneyFlow().ToString());
    }

    // ----- The decimal boundary: both windows commit together or neither does -----

    [Fact]
    public void A_window_volume_that_cannot_be_summed_leaves_the_indicator_as_it_was()
    {
        // Period 2, closes at the midpoint so the signed volume is zero and only the volume total can overflow.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(Make.Bar(12m, 8m, 10m, volume: 5e28m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);

        // 5e28 + 5e28 exceeds decimal.MaxValue: the bar is refused and neither window keeps it.
        Assert.Throws<OverflowException>(() => cmf.Update(Make.Bar(12m, 8m, 10m, volume: 5e28m)));

        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // The window still holds the first bar and now completes with a representable second one: 5e28 + 1e28.
        cmf.Update(Make.Bar(12m, 8m, 10m, volume: 1e28m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void An_overflowing_signed_volume_leaves_the_volume_window_untouched_too()
    {
        // A close far outside its bar's range is not a bar any venue publishes, but the arithmetic must still not
        // leave the two windows a bar apart. Bar 1: ((3.5e28 - 0) - (1 - 3.5e28)) / 1 = 7e28 - 1, x1.
        ChaikinMoneyFlow cmf = new(2);
        cmf.Update(1m, 0m, 3.5e28m, 1m);
        Assert.False(cmf.IsInitialized);

        // Bar 2 would make the signed-volume total 1.4e29 - past decimal.MaxValue - while the volume total is 2.
        Assert.Throws<OverflowException>(() => cmf.Update(1m, 0m, 3.5e28m, 1m));
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        // Bar 3 (10, 8, 10, 1) is +1 and volume 1. The window must pair bar 1 with bar 3, not bar 1 with a bar 2 that
        // was refused: (7e28 - 1 + 1) / (1 + 1) = 3.5e28.
        cmf.Update(10m, 8m, 10m, 1m);

        Assert.True(cmf.IsInitialized);
        Assert.Equal(3.5e28m, cmf.Value);
    }
}
