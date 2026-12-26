using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Botes and Siepman's vortex over the last N bar-to-bar moves:
//   VI+ = sum |high - previous low| / sum TR,   VI- = sum |low - previous high| / sum TR,
//   TR = max(high - low, |high - previous close|, |low - previous close|).
//
// The worked bars, with every move taken by hand:
//   bar            +VM   -VM   TR
//   (10,  8,  9)
//   (12,  9, 11)    4     1     3
//   (13, 10, 12)    4     2     3
//   (11,  7,  8)    1     6     5   the previous close is the far end: 12 - 7
//   (20, 18, 19)   13     7    12   a gap up: 20 - 8, while high - low is 2
//   ( 6,  4,  5)   12    16    15   a gap down: both reaches point down, 6 - 18 and 4 - 20
public class VortexIndicatorTests
{
    private static readonly (decimal High, decimal Low, decimal Close)[] Worked =
        [(10m, 8m, 9m), (12m, 9m, 11m), (13m, 10m, 12m), (11m, 7m, 8m), (20m, 18m, 19m), (6m, 4m, 5m)];

    [Fact]
    public void The_worked_bars_match_at_period_two()
    {
        VortexIndicator vortex = new(2);
        Feed(vortex, Worked[0]);
        Feed(vortex, Worked[1]);
        AssertState(vortex, false, 0m, 0m);

        Feed(vortex, Worked[2]);
        AssertState(vortex, true, 8m / 6m, 3m / 6m);
        Feed(vortex, Worked[3]);
        AssertState(vortex, true, 5m / 8m, 8m / 8m);
        Feed(vortex, Worked[4]);
        AssertState(vortex, true, 14m / 17m, 13m / 17m);
        Feed(vortex, Worked[5]);
        AssertState(vortex, true, 25m / 27m, 23m / 27m);
    }

    [Fact]
    public void Period_one_reads_each_move_alone()
    {
        VortexIndicator vortex = new(1);
        Feed(vortex, Worked[0]);
        AssertState(vortex, false, 0m, 0m);

        (decimal Plus, decimal Minus)[] expected =
            [(4m / 3m, 1m / 3m), (4m / 3m, 2m / 3m), (1m / 5m, 6m / 5m), (13m / 12m, 7m / 12m), (12m / 15m, 16m / 15m)];
        for (int i = 0; i < expected.Length; i++)
        {
            Feed(vortex, Worked[i + 1]);
            AssertState(vortex, true, expected[i].Plus, expected[i].Minus);
        }
    }

    [Theory]
    [InlineData(5)]
    [InlineData(14)]
    public void The_shared_series_matches_sums_taken_with_numpy(int period)
    {
        (int Plus, int Minus, int TrueRange)[] sums = period == 5 ? NumpyPeriod5 : NumpyPeriod14;
        Assert.Equal(Series.Bars.Length - period, sums.Length);
        VortexIndicator vortex = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            if (i < period)
            {
                AssertState(vortex, false, 0m, 0m);
                continue;
            }

            (int plus, int minus, int trueRange) = sums[i - period];
            AssertState(vortex, true, (decimal)plus / trueRange, (decimal)minus / trueRange);
        }
    }

    [Fact]
    public void Negated_prices_swap_the_two_lines()
    {
        VortexIndicator vortex = new(5);
        VortexIndicator mirror = new(5);
        foreach (Ohlcv bar in Series.Bars)
        {
            vortex.Update(bar.High, bar.Low, bar.Close);
            mirror.Update(-bar.Low, -bar.High, -bar.Close);
            AssertState(mirror, vortex.IsInitialized, vortex.MinusVi, vortex.PlusVi);
        }
    }

    [Theory]
    [InlineData("0.000000000001")]
    [InlineData("1000000000000")]
    public void The_price_unit_does_not_change_the_lines(string text)
    {
        decimal unit = decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        VortexIndicator vortex = new(2);
        foreach ((decimal high, decimal low, decimal close) in Worked)
        {
            vortex.Update(high * unit, low * unit, close * unit);
        }

        AssertState(vortex, true, 25m / 27m, 23m / 27m);
    }

    [Fact]
    public void A_flat_market_reads_zero_until_the_range_returns()
    {
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 4; i++)
        {
            vortex.Update(10m, 10m, 10m);
            AssertState(vortex, i >= 2, 0m, 0m);
        }

        vortex.Update(12m, 9m, 11m); // +VM 2, -VM 1, TR 3
        AssertState(vortex, true, 2m / 3m, 1m / 3m);
    }

    [Fact]
    public void Movement_without_true_range_reads_zero()
    {
        // The second bar sits on the previous close, 2 away from both the old high and the old low.
        VortexIndicator vortex = new(1);
        vortex.Update(12m, 8m, 10m);
        vortex.Update(10m, 10m, 10m);
        AssertState(vortex, true, 0m, 0m);
    }

    [Fact]
    public void A_large_bar_leaves_no_rounding_behind()
    {
        VortexIndicator vortex = new(2);
        vortex.Update(1.3m, 1.1m, 1.2m);
        vortex.Update(1e28m, 1.2m, 1.3m);
        vortex.Update(1.4m, 1.2m, 1.3m);
        vortex.Update(1.5m, 1.2m, 1.4m); // +VM 0.3, -VM 0.2, TR 0.3
        vortex.Update(1.6m, 1.3m, 1.5m); // +VM 0.4, -VM 0.2, TR 0.3
        AssertState(vortex, true, 7m / 6m, 4m / 6m);
    }

    [Fact]
    public void A_bar_whose_sum_overflows_changes_nothing()
    {
        VortexIndicator vortex = new(2);
        foreach ((decimal, decimal, decimal) bar in Worked[..3])
        {
            Feed(vortex, bar);
        }

        // Only the true range sum is too large, 2 * half + 3. The movement sums stay near half.
        decimal half = (decimal.MaxValue - 1m) / 2m;
        Assert.Throws<OverflowException>(() => vortex.Update(half, -half, 0m));
        AssertState(vortex, true, 8m / 6m, 3m / 6m);

        Feed(vortex, Worked[3]);
        AssertState(vortex, true, 5m / 8m, 8m / 8m);
    }

    [Fact]
    public void Reset_forgets_the_previous_bar_and_the_sums()
    {
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 4; i++)
        {
            vortex.Update(900m + i, 500m, 700m);
        }

        vortex.Reset();
        Assert.False(vortex.HasInputs);
        AssertState(vortex, false, 0m, 0m);

        Feed(vortex, Worked[0]);
        Feed(vortex, Worked[1]);
        AssertState(vortex, false, 0m, 0m);
        Feed(vortex, Worked[2]);
        AssertState(vortex, true, 8m / 6m, 3m / 6m);
    }

    [Fact]
    public void Single_prices_are_refused_and_change_nothing()
    {
        VortexIndicator vortex = new(2);
        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Quote(9m, 11m)));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Trade(10m)));
        Assert.False(vortex.HasInputs);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-3")]
    [InlineData("2.5")]
    [InlineData("")]
    public void The_factory_refuses_a_bad_period(string period)
    {
        ArgumentException thrown = Assert.ThrowsAny<ArgumentException>(() =>
            new BuiltinIndicatorFactory().Create("VORTEX", new Dictionary<string, string> { ["period"] = period }));
        Assert.Equal("period", thrown.ParamName);
    }

    private static void Feed(VortexIndicator vortex, (decimal High, decimal Low, decimal Close) bar) =>
        vortex.Update(Make.Bar(bar.High, bar.Low, bar.Close));

    private static void AssertState(VortexIndicator vortex, bool initialized, decimal plus, decimal minus)
    {
        Assert.Equal(initialized, vortex.IsInitialized);
        Assert.Equal((plus, minus), (vortex.PlusVi, vortex.MinusVi));
    }

    // Sums of +VM, -VM and TR in cents over Series.Bars, from bar N on, taken with numpy int64 sliding windows.
    private static readonly (int Plus, int Minus, int TrueRange)[] NumpyPeriod5 =
    [
        (995, 528, 844), (1079, 565, 800), (1043, 583, 826), (1055, 555, 784), (1045, 468, 729), (931, 418, 620),
        (840, 434, 654), (834, 486, 666), (851, 577, 762), (706, 965, 909), (604, 1168, 863), (546, 1256, 939),
        (604, 1289, 954), (546, 1384, 976), (603, 1202, 829), (513, 1224, 908), (431, 1437, 960), (375, 1664, 1079),
        (406, 1653, 980), (378, 1686, 1084), (467, 1724, 1107), (554, 1530, 977), (621, 1215, 859), (707, 1074, 922),
        (931, 929, 938), (1108, 637, 807), (1034, 566, 793), (930, 524, 661), (767, 471, 577), (536, 443, 402),
        (383, 453, 434), (516, 363, 445), (566, 413, 534), (686, 493, 645), (701, 585, 641),
    ];

    private static readonly (int Plus, int Minus, int TrueRange)[] NumpyPeriod14 =
    [
        (2418, 1797, 2221), (2347, 2086, 2212), (2344, 2157, 2289), (2353, 2249, 2313), (2217, 2387, 2291), (2026, 2471, 2206),
        (1781, 2745, 2320), (1732, 3011, 2423), (1673, 3358, 2608), (1578, 3572, 2542), (1473, 3739, 2670),
        (1408, 4035, 2773), (1452, 4055, 2734), (1443, 3996, 2705), (1579, 3681, 2555), (1800, 3500, 2745),
        (1970, 3416, 2641), (1882, 3332, 2573), (1827, 3136, 2390), (1743, 2950, 2303), (1823, 2719, 2239),
        (1922, 2432, 2115), (2023, 2031, 1939), (1987, 1896, 1944), (2051, 1757, 1864), (2057, 1580, 1773),
    ];
}
