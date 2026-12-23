using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Choppiness index over the last N bars: 100 * log10(sum(TR) / (highest high - lowest low)) / log10(N).
// The first bar's true range is high - low; every later one also reaches to the previous close.
//
// The decimals below were not taken from the engine. They were computed from the same bars with exact fractions for the
// sums and the ranges and a 60-digit logarithm (Python's fractions and decimal modules), and rounded to 24 places.
public class ChoppinessIndexTests
{
    [Fact]
    public void Two_bars_climbing_end_to_end_read_exactly_zero()
    {
        // TR 1 and 1, range 3 - 1 = 2, log(2 / 2) = 0.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));

        Assert.True(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void The_same_bar_twice_reads_exactly_one_hundred()
    {
        // TR 2 and 2, range 2, log(4 / 2) / log(2) = 1.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));
        chop.Update(Make.Bar(high: 2m, low: 0m, close: 1m));

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3
        // H     L     C    TR                   sum of 3   range          ratio
        // 10    8     9    2
        // 12    9     11   3
        // 11    10    10   1                    6          12 - 8  = 4    3/2
        // 16    14    15   16 - 10 = 6 (gap)    10         16 - 9  = 7    10/7
        // 15    13    14   2                    9          16 - 10 = 6    3/2
        // 14.5  13.5  14   1                    9          16 - 13 = 3    3
        ChoppinessIndex chop = new(3);
        chop.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        chop.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        chop.Update(Make.Bar(high: 11m, low: 10m, close: 10m));
        Assert.True(chop.IsInitialized);
        Check.Close(36.907024642854256290047289m, chop.Value, because: "log(3/2) / log(3)");

        chop.Update(Make.Bar(high: 16m, low: 14m, close: 15m));
        Check.Close(32.465952512796234422863921m, chop.Value, because: "log(10/7) / log(3), the gap counted");

        chop.Update(Make.Bar(high: 15m, low: 13m, close: 14m));
        Check.Close(36.907024642854256290047289m, chop.Value, because: "the window has moved on");

        chop.Update(Make.Bar(high: 14.5m, low: 13.5m, close: 14m));
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Values_match_the_published_formula_on_the_bar_series_to_the_last_places()
    {
        // N = 14, the 14th to the 40th bar of the shared series.
        decimal[] expected =
        [
            43.180557481224829401703217m,
            51.536450072652027583868541m,
            52.188839734743714151746613m,
            53.485437460240258283976433m,
            54.153275089802821097393834m,
            49.040371403147026346602560m,
            45.324750640116148426401523m,
            38.949391221431573045055854m,
            32.525421151540738137423123m,
            28.725968731627502367751265m,
            27.754694973778478882026993m,
            25.201436064417915415193295m,
            24.333631933134773698859326m,
            23.796924065028395545304340m,
            26.278964344392569422506846m,
            30.150348514207785377078965m,
            32.868320969784692538353066m,
            32.879123738977840943971399m,
            33.926145952097257688791530m,
            33.819538225990858960769040m,
            38.899667012374730418700689m,
            45.379519691237042163905301m,
            52.871849031137041108471720m,
            56.895394054112557701681821m,
            56.992979269440488109417452m,
            51.093815712047598490760297m,
            49.988341275308984340429894m,
        ];

        ChoppinessIndex chop = new();
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(i >= 13, chop.IsInitialized);
            Check.Close(i < 13 ? 0m : expected[i - 13], chop.Value, because: $"index {i}");
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(39)]
    [InlineData(40)]
    public void Values_match_a_from_scratch_evaluation_at_other_periods(int period)
    {
        ChoppinessIndex chop = new(period);
        for (int i = 0; i < Series.Bars.Length; i++)
        {
            chop.Update(Make.Bar(Series.Bars[i]));
            if (i < period - 1)
            {
                Assert.Equal(0m, chop.Value);
                continue;
            }

            // The floating-point logarithm is an independent one, good to about 1e-12 at this size.
            Check.Close(FromScratch(i, period), chop.Value, tolerance: 0.000000001m, because: $"period {period}, index {i}");
            Assert.True(chop.Value >= 0m, "the true ranges always add up to at least the range");
        }

        static decimal FromScratch(int last, int period)
        {
            Ohlcv[] window = Series.Bars[(last - period + 1)..(last + 1)];
            double sum = 0d;
            for (int j = last - period + 1; j <= last; j++)
            {
                Ohlcv bar = Series.Bars[j];
                decimal top = j == 0 ? bar.High : Math.Max(bar.High, Series.Bars[j - 1].Close);
                decimal bottom = j == 0 ? bar.Low : Math.Min(bar.Low, Series.Bars[j - 1].Close);
                sum += (double)(top - bottom);
            }

            double range = (double)(window.Max(b => b.High) - window.Min(b => b.Low));
            return (decimal)(100d * Math.Log10(sum / range) / Math.Log10(period));
        }
    }

    [Fact]
    public void A_gap_into_the_window_can_read_above_one_hundred()
    {
        // N = 2. The jump from 0 to 100 is the TR of the second bar. One bar later the bar it jumped from has left, so
        // the 100 is still in the sum while the range is only 1: log(101) / log(2). A clamp would hide it.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 1m, low: 0m, close: 0m));
        chop.Update(Make.Bar(high: 100m, low: 99m, close: 100m));
        Check.Close(1.435529297707004143102025m, chop.Value, because: "log(101/100) / log(2)");

        chop.Update(Make.Bar(high: 100m, low: 99m, close: 99m));
        Check.Close(665.821148275179473717165911m, chop.Value, because: "log(101) / log(2)");

        chop.Update(Make.Bar(high: 100m, low: 99m, close: 99.5m));
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_gap_of_three_into_bars_one_high_reads_exactly_two_hundred()
    {
        // N = 2, previous close 13. TR 13 - 10 = 3, then 1; range 11 - 10 = 1; log(4 / 1) / log(2) = 2.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 14m, low: 12m, close: 13m));
        chop.Update(Make.Bar(high: 11m, low: 10m, close: 10.5m));
        chop.Update(Make.Bar(high: 11m, low: 10m, close: 10.5m));

        Assert.Equal(200m, chop.Value);
    }

    [Fact]
    public void A_window_without_a_range_reads_one_hundred()
    {
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 3; i++)
        {
            chop.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        }

        Assert.True(chop.IsInitialized);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_window_without_a_range_reads_one_hundred_when_it_was_gapped_into()
    {
        // The sum is 5 and the range is 0: still nothing to divide by.
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        chop.Update(Make.Bar(high: 15m, low: 15m, close: 15m));
        chop.Update(Make.Bar(high: 15m, low: 15m, close: 15m));

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void Identical_bars_read_one_hundred_however_small_they_are()
    {
        // This is why a window of height zero reads 100 too.
        foreach (decimal height in new[] { 100m, 1m, 0.0001m })
        {
            ChoppinessIndex chop = new(5);
            for (int i = 0; i < 5; i++)
            {
                chop.Update(10m + height, 10m, 10m);
            }

            Assert.Equal(100m, chop.Value);
        }
    }

    [Theory]
    [InlineData("1000", "0")]
    [InlineData("0.001", "0")]
    [InlineData("1", "250")]
    [InlineData("-1", "0")]
    public void It_does_not_depend_on_the_price_scale_the_price_level_or_the_direction(string factor, string shift)
    {
        decimal k = Series.Parse(factor)[0];
        decimal b = Series.Parse(shift)[0];
        ChoppinessIndex plain = new(5);
        ChoppinessIndex moved = new(5);

        foreach (Ohlcv bar in Series.Bars)
        {
            plain.Update(bar.High, bar.Low, bar.Close);
            decimal x = k * bar.High + b;
            decimal y = k * bar.Low + b;
            moved.Update(Math.Max(x, y), Math.Min(x, y), k * bar.Close + b);
            Assert.Equal(plain.Value, moved.Value);
        }
    }

    [Fact]
    public void Single_values_are_bars_without_height()
    {
        // N = 2 over 1, 2, 3: TR 0, 1, 1. First 1 / 1 = 0 on the scale, then 2 / 1 = 100 once the first value has left.
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(1m);
        chop.UpdateRaw(2m);
        Assert.Equal(0m, chop.Value);

        chop.UpdateRaw(3m);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_ratio_too_large_for_a_decimal_still_has_a_value()
    {
        // N = 2. A gap of 1e28 into bars 0.1 high: the ratio is 1e29 (+ 1), beyond decimal.MaxValue, and its logarithm
        // is an ordinary number. log(1e29) / log(2) = 96.3359147517335080882392634552.
        ChoppinessIndex chop = new(2);
        chop.Update(-10_000_000_000_000_000_000_000_000_000m, -10_000_000_000_000_000_000_000_000_000m, -10_000_000_000_000_000_000_000_000_000m);
        chop.Update(0m, 0m, 0m);
        chop.Update(0.1m, 0m, 0m);

        Check.Close(9633.59147517335080882392634552m, chop.Value, tolerance: 0.00000000000000000001m);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(0)]
    [InlineData(-14)]
    public void A_period_below_two_is_rejected(int period)
    {
        // log(1) = 0 would be the divisor.
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new ChoppinessIndex(period)).ParamName);
    }

    [Fact]
    public void Reset_forgets_the_window_and_the_previous_close()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Bar(high: 9999m, low: 9000m, close: 9500m));
        chop.Update(Make.Bar(high: 9999m, low: 9000m, close: 9500m));

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);

        // The first case again. A remembered close of 9500 would put 9499 into the first true range.
        chop.Update(Make.Bar(high: 2m, low: 1m, close: 2m));
        Assert.False(chop.IsInitialized);
        chop.Update(Make.Bar(high: 3m, low: 2m, close: 3m));
        Assert.Equal(0m, chop.Value);
    }
}
