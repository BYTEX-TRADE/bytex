using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Yang-Zhang OHLC Volatility (Yang & Zhang, 2000):
// sigma_YZ^2 = sigma_o^2 + k * sigma_c^2 + (1 - k) * sigma_RS^2
// where k = 0.34 / (1.34 + (N + 1) / (N - 1)), N >= 2, initialized on bar N + 1.
public class YangZhangVolatilityTests
{
    [Fact]
    public void Flat_bars_produce_zero_volatility_on_initialization()
    {
        YangZhangVolatility yzv = new(3);

        for (int i = 0; i < 3; i++)
        {
            yzv.Update(Make.Bar(high: 100m, low: 100m, close: 100m, open: 100m));
            Assert.True(yzv.HasInputs);
            Assert.False(yzv.IsInitialized);
        }

        yzv.Update(Make.Bar(high: 100m, low: 100m, close: 100m, open: 100m));
        Assert.True(yzv.IsInitialized);
        Assert.Equal(0m, yzv.Value);
        Assert.Equal(0m, yzv.OvernightVolatility);
        Assert.Equal(0m, yzv.OpenCloseVolatility);
        Assert.Equal(0m, yzv.RogersSatchellVolatility);
    }

    [Fact]
    public void Matches_hand_computed_yang_zhang_formula_across_sliding_window()
    {
        // Period N = 3 -> k = 0.34 / (1.34 + 4 / 2) = 0.34 / 3.34
        YangZhangVolatility yzv = new(3);
        (decimal O, decimal H, decimal L, decimal C)[] bars =
        [
            (100m, 102m, 99m, 100m),  // seed previousClose = 100
            (105m, 108m, 104m, 106m), // transition 1
            (102m, 107m, 101m, 105m), // transition 2
            (108m, 112m, 106m, 107m), // transition 3 -> initializes here (bar 4)
            (104m, 106m, 100m, 102m), // transition 4 -> slides window [2, 3, 4]
        ];

        for (int idx = 0; idx < bars.Length; idx++)
        {
            (decimal o, decimal h, decimal l, decimal c) = bars[idx];
            yzv.Update(Make.Bar(high: h, low: l, close: c, open: o));

            if (idx < 3)
            {
                Assert.False(yzv.IsInitialized);
                continue;
            }

            Assert.True(yzv.IsInitialized);
            (double expYz, double expO, double expC, double expRs) = ReferenceYangZhang(bars, idx - 2, 3);
            Check.Close((decimal)expYz, yzv.Value, tolerance: 1e-12m);
            Check.Close((decimal)expO, yzv.OvernightVolatility, tolerance: 1e-12m);
            Check.Close((decimal)expC, yzv.OpenCloseVolatility, tolerance: 1e-12m);
            Check.Close((decimal)expRs, yzv.RogersSatchellVolatility, tolerance: 1e-12m);
        }
    }

    [Fact]
    public void Captures_pure_overnight_gaps_even_when_intraday_ranges_are_zero()
    {
        YangZhangVolatility yzv = new(2);
        yzv.Update(Make.Bar(high: 100m, low: 100m, close: 100m, open: 100m));
        yzv.Update(Make.Bar(high: 110m, low: 110m, close: 110m, open: 110m)); // o1 = ln(1.1)
        yzv.Update(Make.Bar(high: 100m, low: 100m, close: 100m, open: 100m)); // o2 = ln(100/110) = -ln(1.1)

        Assert.True(yzv.IsInitialized);
        Assert.Equal(0m, yzv.OpenCloseVolatility);
        Assert.Equal(0m, yzv.RogersSatchellVolatility);
        Assert.Equal(yzv.OvernightVolatility, yzv.Value);
        // Sample std of [+ln(1.1), -ln(1.1)] with N-1=1 is sqrt(2) * ln(1.1)
        decimal expected = (decimal)(Math.Sqrt(2.0) * Math.Log(1.1));
        Check.Close(expected, yzv.Value, tolerance: 1e-12m);
    }

    [Fact]
    public void Is_strictly_scale_invariant_across_price_magnitudes()
    {
        YangZhangVolatility baseYzv = new(4);
        YangZhangVolatility scaledYzv = new(4);
        (decimal O, decimal H, decimal L, decimal C)[] bars =
        [
            (50m, 53m, 49m, 51m),
            (52m, 55m, 51m, 54m),
            (53m, 56m, 50m, 51m),
            (51.5m, 54m, 50.5m, 53.5m),
            (55m, 58m, 54m, 56m),
        ];

        const decimal factor = 1000m;
        foreach ((decimal o, decimal h, decimal l, decimal c) in bars)
        {
            baseYzv.Update(Make.Bar(h, l, c, open: o));
            scaledYzv.Update(Make.Bar(h * factor, l * factor, c * factor, open: o * factor));
        }

        Assert.True(baseYzv.IsInitialized);
        Check.Close(baseYzv.Value, scaledYzv.Value, tolerance: 1e-12m);
        Check.Close(baseYzv.OvernightVolatility, scaledYzv.OvernightVolatility, tolerance: 1e-12m);
        Check.Close(baseYzv.RogersSatchellVolatility, scaledYzv.RogersSatchellVolatility, tolerance: 1e-12m);
    }

    [Fact]
    public void Reset_restores_clean_state_for_identical_replay()
    {
        YangZhangVolatility yzv = new(3);
        (decimal O, decimal H, decimal L, decimal C)[] bars =
        [
            (100m, 103m, 98m, 101m),
            (102m, 105m, 101m, 104m),
            (103m, 107m, 102m, 103m),
            (105m, 109m, 104m, 108m),
        ];

        foreach ((decimal o, decimal h, decimal l, decimal c) in bars)
        {
            yzv.Update(Make.Bar(h, l, c, open: o));
        }

        decimal firstValue = yzv.Value;
        yzv.Reset();
        Assert.False(yzv.HasInputs);
        Assert.False(yzv.IsInitialized);
        Assert.Equal(0m, yzv.Value);
        Assert.Equal(0m, yzv.OvernightVolatility);
        Assert.Equal(0m, yzv.OpenCloseVolatility);
        Assert.Equal(0m, yzv.RogersSatchellVolatility);

        foreach ((decimal o, decimal h, decimal l, decimal c) in bars)
        {
            yzv.Update(Make.Bar(h, l, c, open: o));
        }

        Assert.True(yzv.IsInitialized);
        Assert.Equal(firstValue, yzv.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(-5)]
    public void Rejects_period_less_than_two(int badPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new YangZhangVolatility(badPeriod));
    }

    [Fact]
    public void Rejects_non_bar_inputs()
    {
        YangZhangVolatility yzv = new(14);
        Assert.Throws<NotSupportedException>(() => yzv.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => yzv.Update(Make.Quote(100m, 101m)));
        Assert.Throws<NotSupportedException>(() => yzv.Update(Make.Trade(100m)));
    }

    private static (double Yz, double Overnight, double OpenClose, double Rs) ReferenceYangZhang(
        (decimal O, decimal H, decimal L, decimal C)[] bars, int startIdx, int n)
    {
        double[] o = new double[n];
        double[] c = new double[n];
        double[] rs = new double[n];
        for (int i = 0; i < n; i++)
        {
            var prev = bars[startIdx + i - 1];
            var cur = bars[startIdx + i];
            double dO = (double)cur.O, dH = (double)cur.H, dL = (double)cur.L, dC = (double)cur.C, dP = (double)prev.C;
            o[i] = Math.Log(dO / dP);
            c[i] = Math.Log(dC / dO);
            double u = Math.Log(dH / dO);
            double d = Math.Log(dL / dO);
            rs[i] = (u * (u - c[i])) + (d * (d - c[i]));
        }

        double meanO = o.Average();
        double meanC = c.Average();
        double varO = o.Sum(x => (x - meanO) * (x - meanO)) / (n - 1);
        double varC = c.Sum(x => (x - meanC) * (x - meanC)) / (n - 1);
        double varRs = Math.Max(0.0, rs.Average());
        double k = 0.34 / (1.34 + ((double)(n + 1) / (n - 1)));
        double varYz = Math.Max(0.0, varO + (k * varC) + ((1.0 - k) * varRs));
        return (Math.Sqrt(varYz), Math.Sqrt(varO), Math.Sqrt(varC), Math.Sqrt(varRs));
    }
}
