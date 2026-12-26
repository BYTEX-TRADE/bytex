using System.Numerics;
using Bytex.Core.Indicators;
using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Unsmoothed Stochastic RSI (Chande & Kroll, 1994):
//   StochRSI = 100 * (RSI - min(RSI, stochasticPeriod)) / (max(RSI, stochasticPeriod) - min(RSI, stochasticPeriod))
// applied strictly to initialized Wilder RSI readings, with a flat RSI range (max == min) reporting 50.
public class StochasticRsiTests
{
    [Fact]
    public void Values_match_the_hand_computed_wilder_table()
    {
        // rsiPeriod = 2, stochasticPeriod = 3, closes = [10, 12, 10, 14, 12, 13]
        //
        // Bar 1: close = 10  (reference price only; RSI not initialized)
        // Bar 2: close = 12  change = +2  -> seed sumGain = 2, sumLoss = 0  (1 of 2 changes; RSI not initialized)
        // Bar 3: close = 10  change = -2  -> seed sumGain = 2, sumLoss = 2  -> RSI #1 = 2/4 * 100 = 50
        // Bar 4: close = 14  change = +4  -> Wilder sumGain = 2 - 1 + 4 = 5, sumLoss = 2 - 1 + 0 = 1
        //                                 -> RSI #2 = 5/6 * 100 = 250/3 (83.333333...)
        // Bar 5: close = 12  change = -2  -> Wilder sumGain = 5 - 2.5 + 0 = 2.5, sumLoss = 1 - 0.5 + 2 = 2.5
        //                                 -> RSI #3 = 2.5/5 * 100 = 50
        //        RSI window = [50, 250/3, 50] -> min = 50, max = 250/3, current = 50
        //        StochRSI = 100 * (50 - 50) / (250/3 - 50) = 0
        // Bar 6: close = 13  change = +1  -> Wilder sumGain = 2.5 - 1.25 + 1 = 2.25, sumLoss = 2.5 - 1.25 + 0 = 1.25
        //                                 -> RSI #4 = 2.25/3.5 * 100 = 450/7 (64.285714...)
        //        RSI window = [250/3, 50, 450/7] -> min = 50, max = 250/3, range = 100/3, current - min = 100/7
        //        StochRSI = 100 * (100/7) / (100/3) = 300/7 (42.857142857142857142857142857...)
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 2, stochasticPeriod: 3);
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];

        for (int i = 0; i < 4; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.True(stochRsi.HasInputs);
            Assert.False(stochRsi.IsInitialized, $"must not initialize on bar {i + 1}");
            Assert.Equal(0m, stochRsi.Value);
        }

        stochRsi.UpdateRaw(closes[4]);
        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        stochRsi.UpdateRaw(closes[5]);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 5)]
    [InlineData(5, 1)]
    [InlineData(2, 3)]
    [InlineData(5, 8)]
    [InlineData(14, 14)]
    public void Values_match_the_naive_reference_on_a_long_series(int rsiPeriod, int stochasticPeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.StochasticRsi(closes, rsiPeriod, stochasticPeriod);
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod, stochasticPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, stochRsi.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, stochRsi.Value, because: $"({rsiPeriod},{stochasticPeriod}) index {i}");
            }
            else
            {
                Assert.Equal(0m, stochRsi.Value);
            }
        }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 5)]
    [InlineData(5, 1)]
    [InlineData(2, 3)]
    [InlineData(5, 8)]
    [InlineData(14, 5)]
    [InlineData(14, 14)]
    public void Values_match_exact_rational_arithmetic_without_rounding_drift(int rsiPeriod, int stochasticPeriod)
    {
        foreach (decimal[] series in new[] { Series.Closes, Series.StockChartsCloses })
        {
            ExactRational?[] exact = ExactStochasticRsi(series, rsiPeriod, stochasticPeriod);
            StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod, stochasticPeriod);

            for (int i = 0; i < series.Length; i++)
            {
                stochRsi.UpdateRaw(series[i]);
                Assert.Equal(exact[i].HasValue, stochRsi.IsInitialized);
                if (exact[i] is { } expected)
                {
                    Check.Close(expected.ToDecimal(), stochRsi.Value, because: $"exact rational ({rsiPeriod},{stochasticPeriod}) index {i}");
                }
            }
        }
    }

    [Fact]
    public void Published_StockCharts_closes_reproduce_exact_rational_stochastic_rsi()
    {
        // StockCharts ChartSchool RSI example (25 closes), RSI(14) with 5-bar stochastic window:
        // bars 19..25 (0-based indices 18..24) are the 7 initialized StochRSI readings.
        (int Index, decimal Expected)[] publishedExact =
        [
            (18, 0.8686585987280729670551602943m),
            (19, 0m),
            (20, 43.343155969073676511706684893m),
            (21, 46.208416445271523349011493062m),
            (22, 0m),
            (23, 87.773067508951264564926601306m),
            (24, 0m),
        ];

        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 14, stochasticPeriod: 5);
        Dictionary<int, decimal> byIndex = publishedExact.ToDictionary(x => x.Index, x => x.Expected);

        for (int i = 0; i < Series.StockChartsCloses.Length; i++)
        {
            stochRsi.UpdateRaw(Series.StockChartsCloses[i]);
            if (byIndex.TryGetValue(i, out decimal expected))
            {
                Assert.True(stochRsi.IsInitialized);
                Check.Close(expected, stochRsi.Value, because: $"StockCharts bar {i + 1}");
            }
            else
            {
                Assert.False(stochRsi.IsInitialized);
            }
        }
    }

    [Fact]
    public void Uninitialized_rsi_values_do_not_enter_the_stochastic_range()
    {
        // An extreme down-then-up move during RSI warm-up yields partial RSI = 0 on bar 2, then initialized
        // RSI values [60, 70, 80] on bars 4, 5, 6. If bar 2's partial 0 had entered the stochastic window,
        // the window min on bar 6 would be 0 instead of 60 and StochRSI would not be 100 or would miscompute bar 5.
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 3, stochasticPeriod: 2);
        decimal[] closes = [100m, 50m, 100m, 150m, 140m];
        // Bar 1: 100 (ref)
        // Bar 2: 50  (change -50, partial RSI = 0)
        // Bar 3: 100 (change +50, partial RSI = 50)
        // Bar 4: 150 (change +50 -> seed sumGain = 100, sumLoss = 50 -> RSI #1 = 200/3)
        // Bar 5: 140 (change -10 -> sumGain = 200/3, sumLoss = 100/3 + 10 = 130/3 -> RSI #2 = 200/330 * 100 = 2000/33)
        // Window of 2 initialized RSIs = [200/3, 2000/33]; since 2000/33 < 200/3, current == min -> StochRSI = 0.
        for (int i = 0; i < 4; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.False(stochRsi.IsInitialized);
            Assert.Equal(0m, stochRsi.Value);
        }

        stochRsi.UpdateRaw(closes[4]);
        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        // Next bar moves down slightly less so RSI rises strictly between RSI #2 and RSI #1, proving neither 0 nor 50 is in the window.
        // Bar 6: 145 (change +5 -> sumGain = 400/9 + 5 = 445/9, sumLoss = 260/9 -> RSI #3 = 445/705 * 100 = 8900/141)
        // Window of 2 initialized RSIs = [2000/33, 8900/141]; current == max -> StochRSI = 100.
        stochRsi.UpdateRaw(145m);
        Assert.Equal(100m, stochRsi.Value);
    }

    [Fact]
    public void Flat_and_monotonic_series_report_the_neutral_midpoint_50()
    {
        // Flat prices -> RSI stays 100 -> flat RSI range -> 50.
        StochasticRelativeStrengthIndex flat = new(5, 5);
        for (int i = 0; i < 20; i++)
        {
            flat.UpdateRaw(77m);
        }

        Assert.True(flat.IsInitialized);
        Assert.Equal(50m, flat.Value);

        // Strictly rising -> RSI stays 100 -> flat RSI range -> 50.
        StochasticRelativeStrengthIndex rising = new(5, 5);
        for (int i = 1; i <= 20; i++)
        {
            rising.UpdateRaw(i);
        }

        Assert.True(rising.IsInitialized);
        Assert.Equal(50m, rising.Value);

        // Strictly falling -> RSI stays 0 -> flat RSI range -> 50.
        StochasticRelativeStrengthIndex falling = new(5, 5);
        for (int i = 20; i >= 1; i--)
        {
            falling.UpdateRaw(i);
        }

        Assert.True(falling.IsInitialized);
        Assert.Equal(50m, falling.Value);

        // Stochastic period of 1 -> every rolling window has a single element -> range is zero -> 50.
        StochasticRelativeStrengthIndex single = new(3, 1);
        foreach (decimal close in Series.Closes.Take(10))
        {
            single.UpdateRaw(close);
        }

        Assert.True(single.IsInitialized);
        Assert.Equal(50m, single.Value);
    }

    [Fact]
    public void Long_flat_price_tail_holds_neutral_without_drift_and_recovers_on_breakout()
    {
        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod: 3, stochasticPeriod: 5);
        foreach (decimal p in new[] { 100m, 105m, 102m, 108m, 104m })
        {
            stochRsi.UpdateRaw(p);
        }

        // Feed 180 completely unchanged closes; once the 5-bar RSI window holds only the constant tail, StochRSI must be exact 50.
        for (int i = 0; i < 180; i++)
        {
            stochRsi.UpdateRaw(104m);
            if (i >= 4)
            {
                Assert.True(stochRsi.IsInitialized);
                Assert.Equal(50m, stochRsi.Value);
            }
        }

        // Breakout above the flat tail pushes RSI strictly above the flat window -> StochRSI snaps to 100.
        stochRsi.UpdateRaw(110m);
        Assert.Equal(100m, stochRsi.Value);
    }

    [Theory]
    [InlineData(-18)]
    [InlineData(18)]
    public void Scale_invariance_holds_across_extreme_decimal_magnitudes(int exponent)
    {
        decimal factor = (decimal)Math.Pow(10d, exponent);
        decimal[] basePrices = [10m, 12m, 10m, 14m, 12m, 13m, 15m, 11m, 16m];
        StochasticRelativeStrengthIndex plain = new(2, 3);
        StochasticRelativeStrengthIndex scaled = new(2, 3);

        foreach (decimal p in basePrices)
        {
            plain.UpdateRaw(p);
            scaled.UpdateRaw(p * factor);
            Assert.Equal(plain.IsInitialized, scaled.IsInitialized);
            Check.Close(plain.Value, scaled.Value);
        }
    }

    [Fact]
    public void Negative_prices_such_as_basis_spreads_match_shifted_positive_prices()
    {
        decimal[] spread = [-50m, -48m, -51m, -46m, -49m, -45m, -52m, -44m, -47m, -43m];
        StochasticRelativeStrengthIndex neg = new(3, 4);
        StochasticRelativeStrengthIndex pos = new(3, 4);

        foreach (decimal p in spread)
        {
            neg.UpdateRaw(p);
            pos.UpdateRaw(p + 1000m);
            Assert.Equal(pos.IsInitialized, neg.IsInitialized);
            Check.Close(pos.Value, neg.Value);
        }
    }

    [Fact]
    public void Large_window_monotonic_deques_match_naive_scan_bit_for_bit()
    {
        const int rsiPeriod = 14;
        const int stochasticPeriod = 250;
        const int totalBars = 1_000;

        StochasticRelativeStrengthIndex stochRsi = new(rsiPeriod, stochasticPeriod);
        RelativeStrengthIndex rsi = new(rsiPeriod);
        Queue<decimal> naiveWindow = new(stochasticPeriod);

        // Deterministic synthetic price series with multi-frequency oscillations and flat segments.
        long state = 20261226L;
        decimal price = 50_000m;
        for (int i = 0; i < totalBars; i++)
        {
            if (i % 97 is >= 0 and < 8)
            {
                // Deliberate flat plateau to stress duplicate extrema eviction.
            }
            else
            {
                state = (1103515245L * state + 12345L) & 0x7FFFFFFFL;
                decimal delta = ((state % 401L) - 200L) * 0.25m;
                price = Math.Max(100m, price + delta);
            }

            stochRsi.UpdateRaw(price);
            rsi.UpdateRaw(price);

            if (!rsi.IsInitialized)
            {
                Assert.False(stochRsi.IsInitialized);
                continue;
            }

            naiveWindow.Enqueue(rsi.Value);
            if (naiveWindow.Count > stochasticPeriod)
            {
                naiveWindow.Dequeue();
            }

            if (naiveWindow.Count < stochasticPeriod)
            {
                Assert.False(stochRsi.IsInitialized);
                continue;
            }

            Assert.True(stochRsi.IsInitialized);
            decimal lo = naiveWindow.Min();
            decimal hi = naiveWindow.Max();
            decimal range = hi - lo;
            decimal expected = range == 0m ? 50m : Math.Clamp((rsi.Value - lo) * 100m / range, 0m, 100m);
            Assert.Equal(expected, stochRsi.Value);
        }
    }

    [Fact]
    public void Every_value_stays_within_0_and_100()
    {
        StochasticRelativeStrengthIndex stochRsi = new(3, 4);
        foreach (decimal close in Series.Closes)
        {
            stochRsi.UpdateRaw(close);
            Assert.InRange(stochRsi.Value, 0m, 100m);
        }
    }

    [Fact]
    public void Bars_trades_and_quotes_feed_the_configured_price_type()
    {
        StochasticRelativeStrengthIndex fromBars = new(2, 3);
        StochasticRelativeStrengthIndex fromTrades = new(2, 3);
        StochasticRelativeStrengthIndex fromRaw = new(2, 3);

        foreach (Ohlcv bar in Series.Bars.Take(12))
        {
            fromBars.Update(Make.Bar(bar));
            fromTrades.Update(Make.Trade(bar.Close));
            fromRaw.UpdateRaw(bar.Close);
        }

        Assert.True(fromRaw.IsInitialized);
        Assert.Equal(fromRaw.Value, fromBars.Value);
        Assert.Equal(fromRaw.Value, fromTrades.Value);

        StochasticRelativeStrengthIndex bid = new(2, 3, PriceType.Bid);
        StochasticRelativeStrengthIndex ask = new(2, 3, PriceType.Ask);
        StochasticRelativeStrengthIndex bidRaw = new(2, 3);
        StochasticRelativeStrengthIndex askRaw = new(2, 3);
        (decimal Bid, decimal Ask)[] quotes =
        [
            (10m, 20m), (12m, 19m), (10m, 21m), (14m, 18m), (12m, 22m), (13m, 17m),
        ];

        foreach ((decimal b, decimal a) in quotes)
        {
            bid.Update(Make.Quote(b, a));
            ask.Update(Make.Quote(b, a));
            bidRaw.UpdateRaw(b);
            askRaw.UpdateRaw(a);
        }

        Assert.Equal(bidRaw.Value, bid.Value);
        Assert.Equal(askRaw.Value, ask.Value);
        Assert.NotEqual(bid.Value, ask.Value);
    }

    [Fact]
    public void Reset_clears_inner_rsi_and_rolling_extrema_completely()
    {
        StochasticRelativeStrengthIndex stochRsi = new(2, 3);
        foreach (decimal p in Series.Closes.Take(15))
        {
            stochRsi.UpdateRaw(p);
        }

        Assert.True(stochRsi.IsInitialized);
        stochRsi.Reset();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];
        for (int i = 0; i < 4; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.False(stochRsi.IsInitialized);
            Assert.Equal(0m, stochRsi.Value);
        }

        stochRsi.UpdateRaw(closes[4]);
        Assert.True(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Value);

        stochRsi.UpdateRaw(closes[5]);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Theory]
    [InlineData("rsiPeriod", "0")]
    [InlineData("rsiPeriod", "-3")]
    [InlineData("stochasticPeriod", "0")]
    [InlineData("stochasticPeriod", "-2")]
    public void Factory_propagates_out_of_range_periods(string key, string value)
    {
        BuiltinIndicatorFactory factory = new();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            factory.Create("STOCHRSI", new Dictionary<string, string> { [key] = value }));
    }

    [Theory]
    [InlineData("rsiPeriod", "?")]
    [InlineData("stochasticPeriod", "abc")]
    [InlineData("priceType", "999")]
    public void Factory_rejects_malformed_parameters(string key, string value)
    {
        BuiltinIndicatorFactory factory = new();
        Assert.Throws<ArgumentException>(() =>
            factory.Create("STOCHRSI", new Dictionary<string, string> { [key] = value }));
    }

    [Fact]
    public void Factory_creates_case_insensitively_with_price_type()
    {
        BuiltinIndicatorFactory factory = new();
        IIndicator indicator = factory.Create("stochrsi", new Dictionary<string, string>
        {
            ["rsiPeriod"] = "2",
            ["stochasticPeriod"] = "3",
            ["priceType"] = "Bid",
        });

        StochasticRelativeStrengthIndex stochRsi = Assert.IsType<StochasticRelativeStrengthIndex>(indicator);
        Assert.Equal(2, stochRsi.RsiPeriod);
        Assert.Equal(3, stochRsi.StochasticPeriod);
        Assert.Equal(PriceType.Bid, stochRsi.PriceType);
        Assert.Equal("STOCHRSI(2,3)", stochRsi.Name);
    }

    /// <summary>
    /// Exact arbitrary-precision rational arithmetic (zero intermediate rounding) used strictly as an independent
    /// mathematical oracle inside this test class.
    /// </summary>
    private readonly struct ExactRational : IComparable<ExactRational>
    {
        public static readonly ExactRational Zero = new(BigInteger.Zero, BigInteger.One);
        public static readonly ExactRational Fifty = new(50, BigInteger.One);
        public static readonly ExactRational Hundred = new(100, BigInteger.One);

        private readonly BigInteger _num;
        private readonly BigInteger _den;

        private ExactRational(BigInteger num, BigInteger den)
        {
            if (den.Sign < 0)
            {
                num = -num;
                den = -den;
            }

            if (num.IsZero)
            {
                _num = BigInteger.Zero;
                _den = BigInteger.One;
                return;
            }

            BigInteger g = BigInteger.GreatestCommonDivisor(BigInteger.Abs(num), den);
            _num = num / g;
            _den = den / g;
        }

        public static ExactRational FromDecimal(decimal value)
        {
            int[] bits = decimal.GetBits(value);
            BigInteger low = (uint)bits[0];
            BigInteger mid = (uint)bits[1];
            BigInteger high = (uint)bits[2];
            BigInteger unscaled = low | (mid << 32) | (high << 64);
            int scale = (bits[3] >> 16) & 0x7F;
            if ((bits[3] & unchecked((int)0x80000000)) != 0)
            {
                unscaled = -unscaled;
            }

            return new ExactRational(unscaled, BigInteger.Pow(10, scale));
        }

        public bool IsZero => _num.IsZero;

        public int Sign => _num.Sign;

        public static ExactRational operator +(ExactRational a, ExactRational b) =>
            new(a._num * b._den + b._num * a._den, a._den * b._den);

        public static ExactRational operator -(ExactRational a, ExactRational b) =>
            new(a._num * b._den - b._num * a._den, a._den * b._den);

        public static ExactRational operator -(ExactRational a) => new(-a._num, a._den);

        public static ExactRational operator *(ExactRational a, ExactRational b) =>
            new(a._num * b._num, a._den * b._den);

        public static ExactRational operator /(ExactRational a, ExactRational b) =>
            new(a._num * b._den, a._den * b._num);

        public static ExactRational operator /(ExactRational a, int divisor) =>
            new(a._num, a._den * divisor);

        public int CompareTo(ExactRational other) => (_num * other._den).CompareTo(other._num * _den);

        public decimal ToDecimal()
        {
            if (_num.IsZero)
            {
                return 0m;
            }

            BigInteger absNum = BigInteger.Abs(_num);
            BigInteger scalePow = BigInteger.Pow(10, 28);
            for (int scale = 28; scale >= 0; scale--, scalePow /= 10)
            {
                BigInteger scaled = absNum * scalePow;
                BigInteger q = BigInteger.DivRem(scaled, _den, out BigInteger r);
                int cmp = (2 * r).CompareTo(_den);
                if (cmp > 0 || (cmp == 0 && !q.IsEven))
                {
                    q++;
                }

                if (q <= (BigInteger)decimal.MaxValue)
                {
                    return new decimal(
                        unchecked((int)(uint)(q & uint.MaxValue)),
                        unchecked((int)(uint)((q >> 32) & uint.MaxValue)),
                        unchecked((int)(uint)(q >> 64)),
                        _num.Sign < 0,
                        (byte)scale);
                }
            }

            throw new OverflowException("Rational value exceeds decimal range.");
        }
    }

    private static ExactRational?[] ExactStochasticRsi(IReadOnlyList<decimal> closes, int rsiPeriod, int stochasticPeriod)
    {
        ExactRational?[] result = new ExactRational?[closes.Count];
        ExactRational? prev = null;
        int changeCount = 0;
        ExactRational sumGain = ExactRational.Zero;
        ExactRational sumLoss = ExactRational.Zero;
        List<ExactRational> rsiWindow = [];

        for (int i = 0; i < closes.Count; i++)
        {
            ExactRational current = ExactRational.FromDecimal(closes[i]);
            if (prev is null)
            {
                prev = current;
                continue;
            }

            ExactRational change = current - prev.Value;
            prev = current;
            ExactRational gain = change.Sign > 0 ? change : ExactRational.Zero;
            ExactRational loss = change.Sign < 0 ? -change : ExactRational.Zero;
            changeCount++;

            if (changeCount <= rsiPeriod)
            {
                sumGain += gain;
                sumLoss += loss;
            }
            else
            {
                sumGain = sumGain - sumGain / rsiPeriod + gain;
                sumLoss = sumLoss - sumLoss / rsiPeriod + loss;
            }

            if (changeCount < rsiPeriod)
            {
                continue;
            }

            ExactRational rsi = sumLoss.IsZero
                ? (sumGain.IsZero ? ExactRational.Fifty : ExactRational.Hundred)
                : ExactRational.Hundred * sumGain / (sumGain + sumLoss);

            rsiWindow.Add(rsi);
            if (rsiWindow.Count > stochasticPeriod)
            {
                rsiWindow.RemoveAt(0);
            }

            if (rsiWindow.Count < stochasticPeriod)
            {
                continue;
            }

            ExactRational lo = rsiWindow[0];
            ExactRational hi = rsiWindow[0];
            for (int j = 1; j < rsiWindow.Count; j++)
            {
                if (rsiWindow[j].CompareTo(lo) < 0)
                {
                    lo = rsiWindow[j];
                }

                if (rsiWindow[j].CompareTo(hi) > 0)
                {
                    hi = rsiWindow[j];
                }
            }

            ExactRational range = hi - lo;
            result[i] = range.IsZero
                ? ExactRational.Fifty
                : ExactRational.Hundred * (rsi - lo) / range;
        }

        return result;
    }
}
