using System.Globalization;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// CHOP = 100 * log10(sum(TR) / (highestHigh - lowestLow)) / log10(period); TR is H - L on the first input and
// max(H, prevClose) - min(L, prevClose) afterwards. Expected decimals were computed outside the engine with
// Python's decimal module at 80 digits, as 100 * (s / range).ln() / Decimal(period).ln() over each window, then
// rounded half-even to the most places a System.Decimal holds.
public class ChoppinessIndexTests
{
    [Fact]
    public void A_ratio_of_one_reads_exactly_zero()
    {
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(2m, 1m, 2m));
        chop.Update(Make.Bar(3m, 2m, 3m));

        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void A_ratio_equal_to_the_period_reads_exactly_one_hundred()
    {
        ChoppinessIndex chop = new(2);

        chop.Update(Make.Bar(2m, 0m, 1m));
        chop.Update(Make.Bar(2m, 0m, 1m));

        Assert.Equal(100m, chop.Value);
    }

    [Theory]
    [InlineData("0.3", "0.1")]
    [InlineData("10.7", "3.1")]
    [InlineData("1.000000000000000003", "1.000000000000000001")]
    [InlineData("123456789012.000000000000000007", "0.000000000000000001")]
    public void Identical_bars_read_exactly_one_hundred_for_every_period(string high, string low)
    {
        // Every true range equals the window's range, so the ratio is the period itself.
        decimal h = decimal.Parse(high, CultureInfo.InvariantCulture);
        decimal l = decimal.Parse(low, CultureInfo.InvariantCulture);
        for (int period = 2; period <= 64; period++)
        {
            ChoppinessIndex chop = new(period);
            for (int i = 0; i < period; i++)
            {
                chop.Update(h, l, l);
            }

            Assert.Equal(100m, chop.Value);
        }
    }

    [Fact]
    public void A_true_range_total_too_long_for_decimal_still_reads_exactly_one_hundred()
    {
        // Twice this 29-digit range needs a thirtieth digit, which RollingWindow.Sum rounds away.
        ChoppinessIndex chop = new(2);
        chop.Update(39614081257.132168796771975172m, 0m, 0m);
        chop.Update(39614081257.132168796771975172m, 0m, 0m);

        Assert.Equal(100m, chop.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(14)]
    [InlineData(50)]
    public void A_straight_trend_reads_exactly_zero(int period)
    {
        // Each bar runs from the previous close to its own high, so the true ranges add up to the range.
        ChoppinessIndex chop = new(period);
        for (int i = 0; i < 3 * period; i++)
        {
            chop.Update(i + 1m, i, i + 1m);
            Assert.Equal(0m, chop.Value);
        }
    }

    [Fact]
    public void Values_match_a_table_with_gaps_and_the_bars_before_warmup()
    {
        // N = 3. TR: 2, 2, 5, 2, 6. Before the third bar the sum and range cover the bars held.
        (decimal High, decimal Low, decimal Close, string Expected)[] rows =
        [
            (10m, 8m, 9m, "0"),
            (11m, 9m, 10m, "26.185950714291487419905422869"),
            (15m, 13m, 14m, "22.875625083857773993207169292"),
            (14m, 12m, 13m, "36.907024642854256290047288566"),
            (9m, 8m, 8m, "49.06157579814926141311259216"),
        ];
        ChoppinessIndex chop = new(3);

        for (int i = 0; i < rows.Length; i++)
        {
            chop.Update(Make.Bar(rows[i].High, rows[i].Low, rows[i].Close));

            Assert.Equal(Series.Parse(rows[i].Expected)[0], chop.Value);
            Assert.True(chop.HasInputs);
            Assert.Equal(i >= 2, chop.IsInitialized);
        }
    }

    [Theory]
    [InlineData(2, 1, "61.993863896413085336127822374")]
    [InlineData(2, 2, "86.86382268662614212050220908")]
    [InlineData(2, 57, "254.11808086932430063093649718")]
    [InlineData(2, 70, "5.984985502752077882928901869")]
    [InlineData(2, 85, "137.72354665664594061450328473")]
    [InlineData(2, 119, "6.3846482024625976444192642838")]
    [InlineData(3, 2, "79.094415767016656403008559172")]
    [InlineData(3, 3, "73.447755340043288476950977915")]
    [InlineData(3, 57, "16.771685086206888879393005572")]
    [InlineData(3, 70, "18.071975502374014953085269896")]
    [InlineData(3, 85, "3.6856825444603535069494591961")]
    [InlineData(3, 119, "20.219256329221142798140797447")]
    [InlineData(14, 13, "39.146874088016867074625494885")]
    [InlineData(14, 14, "45.498382624999114321248418088")]
    [InlineData(14, 57, "47.731120326749197968396490976")]
    [InlineData(14, 70, "43.484306506145497060811458287")]
    [InlineData(14, 85, "32.350406488220776980845499285")]
    [InlineData(14, 119, "43.420663825927131376583025793")]
    [InlineData(50, 49, "51.007764255660272015445954469")]
    [InlineData(50, 50, "51.071867234078120445358410282")]
    [InlineData(50, 57, "50.600653598817479166891326794")]
    [InlineData(50, 70, "52.037882260388504903532111633")]
    [InlineData(50, 85, "42.545570390059251876140915679")]
    [InlineData(50, 119, "50.434515231479734740894795007")]
    public void Values_match_the_independent_calculation_on_a_series_with_gaps(int period, int index, string expected)
    {
        (decimal High, decimal Low, decimal Close)[] bars = Walk(index + 1);
        ChoppinessIndex chop = new(period);

        foreach ((decimal high, decimal low, decimal close) in bars)
        {
            chop.Update(high, low, close);
        }

        Assert.Equal(Series.Parse(expected)[0], chop.Value);
    }

    [Fact]
    public void A_gap_into_the_window_reads_above_one_hundred_until_it_leaves()
    {
        // The second bar's true range is measured from a close of 100: (91 + 1) over a range of 1 at period 2.
        ChoppinessIndex chop = new(2);
        chop.Update(100m, 100m, 100m);
        chop.Update(10m, 9m, 9m);
        chop.Update(10m, 9m, 9m);

        Assert.Equal(Series.Parse("652.35619560570128722941482442")[0], chop.Value);

        chop.Update(10m, 9m, 9m);

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_window_without_a_price_range_reads_one_hundred()
    {
        ChoppinessIndex chop = new(3);
        for (int i = 0; i < 5; i++)
        {
            chop.UpdateRaw(42m);
            Assert.Equal(100m, chop.Value);
        }

        // A move ends the flat window: one true range of 1 over a range of 1.
        chop.UpdateRaw(43m);
        Assert.Equal(0m, chop.Value);
    }

    [Fact]
    public void A_flat_window_after_a_gap_reads_one_hundred()
    {
        // The oldest true range is 90 while the window's own prices are all 10.
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(100m);
        chop.UpdateRaw(10m);
        chop.UpdateRaw(10m);

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_close_outside_its_bar_cannot_take_the_value_below_zero()
    {
        // True ranges of 0 against a range of 4: no logarithm to take.
        ChoppinessIndex chop = new(2);
        chop.Update(1m, 1m, 5m);
        chop.Update(5m, 5m, 5m);

        Assert.Equal(0m, chop.Value);

        // True ranges of 1 and 1 against a range of 101: the logarithm would be negative.
        chop.Reset();
        chop.Update(1m, 0m, 100m);
        chop.Update(101m, 100m, 100m);

        Assert.Equal(0m, chop.Value);
    }

    [Theory]
    [InlineData("0.0000000001")]
    [InlineData("1000000000000")]
    public void The_value_does_not_depend_on_the_price_scale(string text)
    {
        decimal scale = Series.Parse(text)[0];
        ChoppinessIndex plain = new(14);
        ChoppinessIndex scaled = new(14);

        foreach ((decimal high, decimal low, decimal close) in Walk(100))
        {
            plain.Update(high, low, close);
            scaled.Update(high * scale, low * scale, close * scale);

            Assert.Equal(plain.Value, scaled.Value);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(14)]
    public void A_long_run_matches_a_window_by_window_recalculation(int period)
    {
        // Every 97th bar has a far higher high, so large samples keep entering and leaving the running sum.
        (decimal High, decimal Low, decimal Close)[] bars = Walk(5000)
            .Select((b, i) => i % 97 == 0 ? (b.High * 1000000000000m, b.Low, b.Close) : (b.High + 0.000000000000000007m, b.Low, b.Close))
            .ToArray();
        ChoppinessIndex chop = new(period);
        List<decimal> trueRanges = [];

        for (int i = 0; i < bars.Length; i++)
        {
            chop.Update(bars[i].High, bars[i].Low, bars[i].Close);
            trueRanges.Add(i == 0 ? bars[i].High - bars[i].Low
                : Math.Max(bars[i].High, bars[i - 1].Close) - Math.Min(bars[i].Low, bars[i - 1].Close));

            int from = Math.Max(0, i - period + 1);
            (decimal High, decimal Low, decimal Close)[] window = bars[from..(i + 1)];
            decimal range = window.Max(b => b.High) - window.Min(b => b.Low);
            decimal sum = trueRanges.Skip(from).Sum();
            decimal expected = sum == range ? 0m : 100m * DecimalMath.Log10(sum / range) / DecimalMath.Log10(period);

            Check.Close(expected, chop.Value, 0.000000000000000000000001m, $"bar {i}");
        }
    }

    [Fact]
    public void Reset_forgets_the_previous_close_and_the_window()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(100m, 90m, 95m);
        chop.Update(300m, 200m, 250m);
        chop.Update(500m, 400m, 450m);

        chop.Reset();

        Assert.False(chop.HasInputs);
        Assert.False(chop.IsInitialized);
        Assert.Equal(0m, chop.Value);
        chop.Update(2m, 0m, 1m);
        chop.Update(2m, 0m, 1m);
        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_quote_is_read_as_its_mid_price()
    {
        ChoppinessIndex chop = new(2);
        chop.Update(Make.Quote(bid: 9m, ask: 11m));
        chop.Update(Make.Trade(12m));

        // Range 2, true ranges 0 and 2.
        Assert.Equal(0m, chop.Value);
        chop.Update(Make.Trade(10m));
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

    [Fact]
    public void A_bar_that_cannot_be_measured_leaves_the_state_as_it_was()
    {
        decimal huge = decimal.MaxValue;
        ChoppinessIndex chop = new(3);
        ChoppinessIndex control = new(3);
        foreach (ChoppinessIndex indicator in new[] { chop, control })
        {
            indicator.Update(huge * 0.6m, 0m, 1m);
        }

        // The true range itself overflows, then the sum of the true ranges does.
        Assert.Throws<OverflowException>(() => chop.Update(huge, -huge, 0m));
        Assert.Throws<OverflowException>(() => chop.Update(huge * 0.6m, 0m, 2m));
        Assert.Equal(control.Value, chop.Value);

        // The next true range is measured from the last accepted close, 1, not from the refused 2.
        foreach (ChoppinessIndex indicator in new[] { chop, control })
        {
            for (int i = 0; i < 3; i++)
            {
                indicator.Update(5m, 3m, 4m);
            }
        }

        // True ranges 4, 2 and 2 over a range of 2, at period 3.
        Assert.Equal(control.Value, chop.Value);
        Assert.Equal(Series.Parse("126.18595071429148741990542287")[0], chop.Value);
    }

    [Fact]
    public void Prices_near_the_decimal_limit_are_measured()
    {
        decimal high = decimal.MaxValue;
        ChoppinessIndex chop = new(14);
        for (int i = 0; i < 20; i++)
        {
            chop.Update(high, high - 2m, high - 1m);
        }

        Assert.Equal(100m, chop.Value);
    }

    [Fact]
    public void A_ratio_too_large_for_decimal_is_still_measured()
    {
        // A gap from decimal.MaxValue into a window 1e-28 wide: sum / range is about 7.9e56, and
        // 100 * log2(sum / range) is the value at period 2.
        ChoppinessIndex chop = new(2);
        chop.UpdateRaw(decimal.MaxValue);
        chop.Update(0.0000000000000000000000000001m, 0m, 0m);
        chop.Update(0.0000000000000000000000000001m, 0m, 0m);

        Assert.Equal(Series.Parse("18901.398665684614574036894403")[0], chop.Value);
    }

    [Fact]
    public void A_comma_decimal_culture_changes_nothing()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        comma.NumberFormat.NumberDecimalSeparator = ",";
        comma.NumberFormat.NegativeSign = "~";
        try
        {
            CultureInfo.CurrentCulture = comma;
            ChoppinessIndex chop = (ChoppinessIndex)new BuiltinIndicatorFactory()
                .Create("chop", new Dictionary<string, string> { ["period"] = "3" });
            chop.Update(10.5m, 8.5m, 9.5m);
            chop.Update(11.5m, 9.5m, 10.5m);

            Assert.Equal("CHOP(3)", chop.Name);
            Assert.Equal(Series.Parse("26.185950714291487419905422869")[0], chop.Value);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    // A Lehmer walk in hundredths with a jump of nine every seventh bar, alternately up and down.
    private static (decimal High, decimal Low, decimal Close)[] Walk(int count)
    {
        long seed = 20270101;
        long Next(int bound)
        {
            seed = seed * 48271 % 2147483647;
            return seed % bound;
        }

        var bars = new (decimal, decimal, decimal)[count];
        long last = 100000;
        for (int i = 0; i < count; i++)
        {
            long open = last;
            if (i > 0 && i % 7 == 0)
            {
                open += i / 7 % 2 == 1 ? 900 : -900;
            }

            last = open + Next(401) - 200;
            long high = Math.Max(open, last) + Next(120);
            long low = Math.Min(open, last) - Next(120);
            bars[i] = (high / 100m, low / 100m, last / 100m);
        }

        return bars;
    }
}
