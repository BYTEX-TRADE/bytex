using System.Numerics;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CMF = sum(volume * (2 * close - high - low) / (high - low)) / sum(volume) over the window.
// Expected values are worked out by hand, or with exact fractions outside the engine where a comment says so.
public class ChaikinMoneyFlowTests
{
    // Bar 1 closes three quarters of the way up: multiplier 0.5, money flow 1.5. Bar 2 closes on its low: -1.
    // (1.5 - 1) / 4 = 0.125.
    [Fact]
    public void The_worked_example_reads_one_eighth()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Make.Bar(12m, 8m, 11m, 3m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 8m, 1m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(0.125m, cmf.Value);
    }

    // The third bar closes on its high with volume 4, and the first leaves: (-1 + 4) / 5 = 0.6.
    [Fact]
    public void The_oldest_bar_leaves_the_window()
    {
        ChaikinMoneyFlow cmf = Fed(2, (12m, 8m, 11m, 3m), (12m, 8m, 8m, 1m), (12m, 8m, 12m, 4m));

        Assert.Equal(0.6m, cmf.Value);
    }

    [Theory]
    [InlineData(12, 1)]     // on the high
    [InlineData(8, -1)]     // on the low
    [InlineData(10, 0)]     // in the middle
    public void Where_every_bar_closes_sets_the_bounds(int close, int expected)
    {
        ChaikinMoneyFlow cmf = Fed(3, (12m, 8m, close, 0.7m), (12m, 8m, close, 13m), (12m, 8m, close, 5.123m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(expected, cmf.Value);
    }

    // sum(flow) / sum(volume) over the shared series, computed with exact rational arithmetic and rounded to 24 places.
    [Theory]
    [InlineData(5, 5, "0.148330757589651495705755")]
    [InlineData(5, 6, "0.257942202184428901039398")]
    [InlineData(5, 40, "0.608558029908896060184907")]
    [InlineData(20, 20, "-0.044029989966359607795409")]
    [InlineData(20, 21, "-0.115095296493667677656322")]
    [InlineData(20, 40, "-0.049183342932797521254415")]
    public void It_matches_values_computed_with_exact_fractions(int period, int bars, string expected)
    {
        ChaikinMoneyFlow cmf = new(period);
        foreach (Ohlcv bar in Series.Bars.Take(bars))
        {
            cmf.Update(Make.Bar(bar));
        }

        Check.Close(Series.Parse(expected)[0], cmf.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(14)]
    [InlineData(40)]
    public void On_every_bar_it_equals_the_published_formula_over_the_window(int period)
    {
        decimal?[] expected = Reference.ChaikinMoneyFlow(Series.Bars, period);
        ChaikinMoneyFlow cmf = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            cmf.Update(Make.Bar(Series.Bars[i]));

            Assert.Equal(expected[i] is not null, cmf.IsInitialized);
            Check.Close(expected[i] ?? 0m, cmf.Value, because: $"period {period}, bar {i + 1}");
            Assert.InRange(cmf.Value, -1m, 1m);
        }
    }

    // The flat bar adds 0 to the flow and 3 to the volume: (1 + 0) / 4 = 0.25. Leaving its volume out would read 1.
    [Fact]
    public void A_bar_without_a_range_adds_volume_but_no_direction()
    {
        ChaikinMoneyFlow cmf = Fed(2, (12m, 8m, 12m, 1m), (12m, 12m, 12m, 3m));

        Assert.Equal(0.25m, cmf.Value);
    }

    [Fact]
    public void A_window_of_flat_bars_that_traded_is_balanced_and_ready()
    {
        ChaikinMoneyFlow cmf = Fed(2, (9m, 9m, 9m, 0.001m), (9m, 9m, 9m, 7m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void A_window_without_volume_is_not_ready_until_something_trades()
    {
        ChaikinMoneyFlow cmf = Fed(2, (12m, 8m, 12m, 0m), (12m, 8m, 12m, 0m));
        Assert.True(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 12m, 2m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(1m, cmf.Value);

        // One bar with volume is still in the window, then none is.
        cmf.Update(Make.Bar(12m, 8m, 8m, 0m));
        Assert.True(cmf.IsInitialized);
        Assert.Equal(1m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 8m, 0m));
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    // Multipliers of -1/3 and 1, which no decimal holds exactly. The huge bar must take all of itself out of the window, or
    // the small bars that follow are measured against a remainder larger than they are.
    [Fact]
    public void A_huge_bar_leaves_nothing_behind_when_it_expires()
    {
        ChaikinMoneyFlow cmf = Fed(2, (4m, 1m, 2m, 1e24m), (4m, 1m, 2m, 0.001m), (4m, 1m, 4m, 0.001m));

        Assert.Equal(1m / 3m, cmf.Value);
    }

    // A multiplier of -1/3 on a volume of 3 is -1, and so are three of them on a volume of 1. One bought brings either to 0.
    [Fact]
    public void Thirds_that_cancel_leave_exactly_zero()
    {
        Assert.Equal(0m, Fed(2, (4m, 1m, 2m, 3m), (4m, 1m, 4m, 1m)).Value);
        Assert.Equal(0m, Fed(4, (4m, 1m, 2m, 1m), (4m, 1m, 2m, 1m), (4m, 1m, 2m, 1m), (4m, 1m, 4m, 1m)).Value);
    }

    // 12e28 is more than a decimal can hold. The share of it that was bought is still 6 in 12, and then 6 in 7,
    // which read (6 - 6) / 12 and (6 - 1) / 7.
    [Fact]
    public void A_volume_total_beyond_decimal_is_still_measured()
    {
        ChaikinMoneyFlow cmf = Fed(2, (12m, 8m, 8m, 6e28m), (12m, 8m, 12m, 6e28m));
        Assert.Equal(0m, cmf.Value);

        cmf.Update(Make.Bar(12m, 8m, 8m, 1e28m));
        Assert.Equal(5m / 7m, cmf.Value);
    }

    // The smallest price step and size the engine can express. Close two steps up a range of three is a multiplier of 1/3,
    // on 1 unit of volume; the second bar closes on its low with 2: (1/3 - 2) / 3 = -5/9.
    [Fact]
    public void The_smallest_prices_and_volumes_keep_their_precision()
    {
        ChaikinMoneyFlow cmf = new(2);

        cmf.Update(Finest(high: 4, low: 1, close: 3, volume: 1));
        cmf.Update(Finest(high: 4, low: 1, close: 1, volume: 2));

        Assert.Equal(-5m / 9m, cmf.Value);
    }

    [Theory]
    [InlineData(12, 8, 13)]     // closed above the high
    [InlineData(12, 8, 7)]      // closed below the low
    [InlineData(8, 12, 10)]     // the high is below the low
    public void A_bar_that_contradicts_itself_is_refused_and_not_counted(int high, int low, int close)
    {
        ChaikinMoneyFlow cmf = new(2);
        Assert.Throws<ArgumentException>(() => cmf.Update(Make.Bar(high, low, close, 5m)));
        Assert.False(cmf.HasInputs);

        cmf.Update(Make.Bar(12m, 8m, 11m, 3m));
        Assert.Throws<ArgumentException>(() => cmf.Update(Make.Bar(high, low, close, 5m)));
        Assert.False(cmf.IsInitialized);

        cmf.Update(Make.Bar(12m, 8m, 8m, 1m));
        Assert.Equal(0.125m, cmf.Value);
    }

    // Turning every bar upside down swaps buying and selling. Moving and stretching the price axis, or counting volume in
    // another unit, changes neither.
    [Fact]
    public void It_measures_position_and_share_rather_than_price_or_size()
    {
        ChaikinMoneyFlow plain = new(7);
        ChaikinMoneyFlow mirrored = new(7);
        ChaikinMoneyFlow rescaled = new(7);
        foreach (Ohlcv bar in Series.Bars)
        {
            plain.Update(Make.Bar(bar.High, bar.Low, bar.Close, bar.Volume));
            mirrored.Update(Make.Bar(-bar.Low, -bar.High, -bar.Close, bar.Volume));
            rescaled.Update(Make.Bar(3m * bar.High + 50m, 3m * bar.Low + 50m, 3m * bar.Close + 50m, 1000m * bar.Volume));

            Assert.Equal(-plain.Value, mirrored.Value);
            Assert.Equal(plain.Value, rescaled.Value);
        }
    }

    // Ten thousand bars of awkward ranges, sizes from a thousandth to a hundred billion, flat bars and bars without volume.
    // The expected value is one fraction per window, added up over a common denominator and rounded once.
    [Theory]
    [InlineData(1)]
    [InlineData(20)]
    public void A_long_run_stays_exact_to_the_last_digit(int period)
    {
        ChaikinMoneyFlow cmf = new(period);
        List<(long High, long Low, long Close, long Volume)> bars = [];
        long state = 1;
        long Next(long below) => (state = state * 48271 % 2147483647) % below;

        for (int i = 0; i < 10_000; i++)
        {
            long low = 1 + Next(500_000);
            long range = Next(9) == 0 ? 0 : 1 + Next(9973);
            long volume = Next(7) == 0 ? 0 : (1 + Next(999)) * (Next(50) == 0 ? 100_000_000_000 : 1);
            bars.Add((low + range, low, low + Next(range + 1), volume));
            (long h, long l, long c, long v) = bars[^1];
            cmf.Update(Make.Bar(h / 10_000m, l / 10_000m, c / 10_000m, v / 1000m));

            if (i + 1 < period)
            {
                continue;
            }

            BigInteger numerator = 0;
            BigInteger denominator = 1;
            BigInteger total = 0;
            foreach ((long high, long bottom, long close, long size) in bars.TakeLast(period))
            {
                total += size;
                if (high != bottom)
                {
                    numerator = numerator * (high - bottom) + (BigInteger)(2 * close - high - bottom) * size * denominator;
                    denominator *= high - bottom;
                }
            }

            Assert.Equal(!total.IsZero, cmf.IsInitialized);
            Check.Close(total.IsZero ? 0m : Nearest(numerator, denominator * total), cmf.Value, tolerance: 0m, because: $"bar {i + 1}");
        }
    }

    /// <summary>The fraction rounded to 28 decimal places.</summary>
    private static decimal Nearest(BigInteger numerator, BigInteger denominator)
    {
        BigInteger scaled = BigInteger.Abs(numerator) * BigInteger.Pow(10, 28);
        BigInteger whole = BigInteger.DivRem(scaled, denominator, out BigInteger rest);
        return numerator.Sign * ((decimal)(2 * rest >= denominator ? whole + 1 : whole) / 1e28m);
    }

    [Fact]
    public void Prices_below_zero_are_read_by_their_place_in_the_range()
    {
        // From -12 to -8, a close at -9 is three quarters of the way up.
        Assert.Equal(0.5m, Fed(1, (-8m, -12m, -9m, 5m)).Value);
    }

    [Fact]
    public void It_refuses_what_has_no_range_or_no_volume()
    {
        ChaikinMoneyFlow cmf = new(2);

        Assert.Throws<NotSupportedException>(() => cmf.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => cmf.Update(Make.Trade(10m)));
        Assert.False(cmf.HasInputs);
    }

    [Fact]
    public void Reset_forgets_a_partly_filled_window()
    {
        ChaikinMoneyFlow cmf = Fed(2, (12m, 8m, 8m, 100m));

        cmf.Reset();
        Assert.False(cmf.HasInputs);

        cmf.Update(Make.Bar(12m, 8m, 11m, 3m));
        Assert.False(cmf.IsInitialized);
        cmf.Update(Make.Bar(12m, 8m, 8m, 1m));
        Assert.Equal(0.125m, cmf.Value);
    }

    /// <summary>A bar in units of 1e-18, the finest precision a price or a quantity takes.</summary>
    private static Bar Finest(int high, int low, int close, int volume)
    {
        static Price Steps(int count) => new(count * 1e-18m, Price.MaxPrecision);
        return new Bar(Make.CandleSeries, Steps(close), Steps(high), Steps(low), Steps(close),
            new Quantity(volume * 1e-18m, Quantity.MaxPrecision), Make.Epoch2024, Make.Epoch2024);
    }

    private static ChaikinMoneyFlow Fed(int period, params (decimal High, decimal Low, decimal Close, decimal Volume)[] bars)
    {
        ChaikinMoneyFlow cmf = new(period);
        foreach ((decimal high, decimal low, decimal close, decimal volume) in bars)
        {
            cmf.Update(Make.Bar(high, low, close, volume));
        }

        return cmf;
    }
}
