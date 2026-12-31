using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CHOP = 100 * log10(sum of N true ranges / (highest high - lowest low)) / log10(N).
// The expectations are ratios whose logarithm is known without computing one, printed constants, or a reference that
// takes logarithms digit by digit; none of them uses the series the engine uses.
public class ChoppinessIndexTests
{
    [Fact]
    public void A_market_going_one_way_reads_0_and_one_repeating_its_range_reads_100()
    {
        ChoppinessIndex oneWay = new(2);
        oneWay.Update(Make.Bar(2m, 1m, 2m));
        oneWay.Update(Make.Bar(3m, 2m, 3m)); // travelled 1 + 1, range 3 - 1: ratio 1
        Assert.Equal(0m, oneWay.Value);

        ChoppinessIndex sideways = new(2);
        sideways.Update(Make.Bar(2m, 0m, 1m));
        sideways.Update(Make.Bar(2m, 0m, 1m)); // travelled 2 + 2, range 2: ratio 2
        Assert.Equal(100m, sideways.Value);
    }

    [Theory]
    // The market climbs a stair of steps one unit high and spends `ratio` bars on each, so it travels `period` units
    // over a range of period / ratio. The value is 100 * log(ratio) / log(period).
    [InlineData(4, 2, "50")]
    [InlineData(9, 3, "50")]
    [InlineData(196, 14, "50")]
    [InlineData(8, 2, "33.333333333333333333333333333")]
    [InlineData(27, 9, "66.666666666666666666666666667")]
    [InlineData(14, 1, "0")]
    [InlineData(14, 14, "100")]
    [InlineData(1000, 1000, "100")]
    [InlineData(10, 2, "30.102999566398119521373889472")] // log10(2), OEIS A007524
    [InlineData(10, 5, "69.897000433601880478626110528")] // 1 - log10(2)
    public void A_stair_reads_the_logarithm_of_the_bars_per_step(int period, int ratio, string expected)
    {
        ChoppinessIndex chop = new(period);

        for (int i = 0; i < period; i++)
        {
            decimal floor = 500m + i / ratio;
            chop.Update(Make.Bar(floor + 1m, floor, floor + 1m));
        }

        Check.Close(Series.Parse(expected)[0], chop.Value, 0.000000000000000000000001m);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(40)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period)
    {
        decimal?[] want = Reference.Choppiness(Series.Bars, period);
        ChoppinessIndex chop = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));

            Assert.Equal(want[i].HasValue, chop.IsInitialized);
            Check.Close(want[i] ?? 0m, chop.Value, because: $"index {i}");
        }
    }

    [Theory]
    [InlineData(13, 200)] // down into the window: true ranges 3 and 1, range 1, log2(4) = 2
    [InlineData(8, 200)]  // up into the window: the same distance from below
    [InlineData(1_048_585, 2000)] // a very long way: 1,048,575 and 1, log2(1,048,576) = 20
    [InlineData(11, 100)] // no gap: true ranges 1 and 1
    public void A_gap_into_the_window_is_not_capped_at_100(int closeBefore, int expected)
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(closeBefore, closeBefore, closeBefore));
        chop.Update(Make.Bar(11m, 10m, 10.5m));
        chop.Update(Make.Bar(11m, 10m, 10.5m));
        Assert.Equal(expected, chop.Value);

        chop.Update(Make.Bar(11m, 10m, 10.5m)); // the gap has left the window
        Assert.Equal(100m, chop.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(14)]
    public void Only_a_gap_into_the_window_takes_it_out_of_0_to_100(int period)
    {
        // Every third bar jumps, so windows start on a gap, just after one and well after one.
        ChoppinessIndex chop = new(period);
        List<(decimal High, decimal Low, decimal Close)> bars = [];
        int above = 0;
        for (int i = 0; i < 400; i++)
        {
            decimal low = 1000m + i * 37 % 101 / 4m + (i % 3 == 0 ? i * 53 % 89 : 0);
            decimal height = i * 29 % 23 / 8m;
            bars.Add((low + height, low, low + height * (i % 5) / 4m));
            chop.Update(Make.Bar(bars[i].High, bars[i].Low, bars[i].Close));
            if (i < period)
            {
                continue;
            }

            (decimal High, decimal Low, decimal Close)[] window = bars.Skip(i - period + 1).ToArray();
            decimal before = bars[i - period].Close;
            bool gap = before > window.Max(b => b.High) || before < window.Min(b => b.Low);
            Assert.True(chop.Value >= 0m, $"{chop.Value} at bar {i}");
            Assert.True(gap || chop.Value <= 100m, $"{chop.Value} at bar {i} without a gap");
            above += chop.Value > 100m ? 1 : 0;
        }

        Assert.True(period > 3 || above > 0, "no window went above 100, so the gap was never exercised");
    }

    [Theory]
    [InlineData(50)] // flat from the start
    [InlineData(70)] // a gap, then flat: distance without any range
    public void A_window_without_any_range_reads_100_and_recovers(int closeBefore)
    {
        ChoppinessIndex chop = new(3);
        chop.UpdateRaw(closeBefore);
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(50m, 50m, 50m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);

        chop.Update(Make.Bar(51m, 50m, 51m));
        chop.Update(Make.Bar(52m, 51m, 52m));
        chop.Update(Make.Bar(53m, 52m, 53m)); // true ranges 1 + 1 + 1, range 3
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void It_depends_on_the_window_and_the_close_before_it_and_on_nothing_older()
    {
        const int period = 6;
        ChoppinessIndex running = new(period);
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            running.Update(Make.Bar(Series.Bars[i]));
            if (i < period)
            {
                continue;
            }

            ChoppinessIndex fresh = new(period);
            fresh.UpdateRaw(Series.Bars[i - period].Close);
            foreach (Ohlcv bar in Series.Bars[(i - period + 1)..(i + 1)])
            {
                fresh.Update(Make.Bar(bar));
            }

            Assert.Equal(fresh.Value, running.Value);
        }
    }

    [Fact]
    public void Neither_the_unit_of_price_nor_its_level_changes_the_value()
    {
        ChoppinessIndex plain = new(7);
        ChoppinessIndex cents = new(7);
        ChoppinessIndex raised = new(7);
        ChoppinessIndex mirrored = new(7);
        foreach (Ohlcv bar in Series.Bars)
        {
            plain.Update(bar.High, bar.Low, bar.Close);
            cents.Update(bar.High * 100m, bar.Low * 100m, bar.Close * 100m);
            raised.Update(bar.High + 65_000m, bar.Low + 65_000m, bar.Close + 65_000m);
            mirrored.Update(300m - bar.Low, 300m - bar.High, 300m - bar.Close);

            Check.Close(plain.Value, cents.Value);
            Check.Close(plain.Value, raised.Value);
            Check.Close(plain.Value, mirrored.Value);
        }
    }

    [Fact]
    public void Single_values_are_measured_by_their_changes()
    {
        ChoppinessIndex chop = new(4);
        foreach (decimal value in new[] { 1m, 2m, 1m, 2m }) // no range on the first, then 1 + 1 + 1 over a range of 1
        {
            chop.UpdateRaw(value);
        }

        Check.Close(79.24812503605780907268694720m, chop.Value); // log4(3) = log2(3) / 2, OEIS A020857
    }

    [Theory]
    // A close `ratio` + 9 before two bars from 10 to 11 makes the true ranges ratio - 1 and 1 over a range of 1, and with
    // a period of 2 the value is 100 * log2(ratio).
    [InlineData(3, "158.49625007211561814537389439")] // log2(3), OEIS A020857
    [InlineData(5, "232.19280948873623478703194295")] // log2(5), OEIS A020858
    [InlineData(7, "280.73549220576041074419693172")] // log2(7), OEIS A020860
    [InlineData(10, "332.19280948873623478703194295")] // log2(10), OEIS A020862
    [InlineData(100, "664.38561897747246957406388589")] // 2 * log2(10)
    public void The_logarithm_agrees_with_printed_constants(int ratio, string expected)
    {
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(ratio + 9m);
        chop.Update(Make.Bar(11m, 10m, 10.5m));
        chop.Update(Make.Bar(11m, 10m, 10.5m));

        Check.Close(Series.Parse(expected)[0], chop.Value, 0.000000000000000000000001m);
    }

    [Fact]
    public void Bars_with_the_high_below_the_low_read_as_no_range_and_leave_with_the_window()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(10m, 11m, 10.5m));
        chop.Update(Make.Bar(10m, 11m, 10.5m)); // highest high 10, lowest low 11
        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);

        chop.Update(Make.Bar(12m, 11m, 11m)); // the bad bar's low is no lower: range 12 - 11
        Assert.InRange(chop.Value, 0m, 200m);

        chop.Update(Make.Bar(12m, 11m, 12m));
        chop.Update(Make.Bar(13m, 12m, 13m)); // true ranges 1 + 1, range 2: only sound bars are left
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void One_bad_bar_among_sound_ones_never_stops_the_indicator()
    {
        const int period = 5;
        for (int bad = 0; bad < 30; bad++)
        {
            ChoppinessIndex chop = new(period);
            ChoppinessIndex sound = new(period);
            for (int i = 0; i < 30; i++)
            {
                Ohlcv bar = Series.Bars[i];
                sound.Update(Make.Bar(bar));
                chop.Update(i == bad ? Make.Bar(bar.Low, bar.High, bar.Close) : Make.Bar(bar));

                Assert.True(chop.Value >= 0m, $"{chop.Value} at bar {i}, bad bar {bad}");
                if (i >= bad + period || i < bad)
                {
                    Assert.Equal(sound.Value, chop.Value);
                }
            }
        }
    }

    [Fact]
    public void A_close_outside_its_own_bar_does_not_take_the_value_below_0()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(11m, 10m, 20m)); // closes above its high, so the way up to 20 is in no true range
        chop.Update(Make.Bar(21m, 20m, 20.5m)); // travelled 1 + 1, range 21 - 10

        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void Zero_and_negative_prices_are_measured_like_any_others()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(1m, -1m, 0m));
        chop.Update(Make.Bar(1m, -1m, 0m)); // travelled 2 + 2, range 2
        Assert.Equal(100m, chop.Value);

        chop.Reset();
        chop.Update(Make.Bar(0m, 0m, 0m));
        chop.Update(Make.Bar(0m, 0m, 0m));
        Assert.Equal(100m, chop.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_refused(int period)
    {
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period)).ParamName);
    }
}
