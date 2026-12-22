using System.Globalization;
using System.Numerics;
using Bytex.Core.Indicators;
using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chande & Kroll Stochastic RSI (unsmoothed): places the current initialized Wilder RSI reading inside the
// highest-lowest RSI range over the last `lookback` initialized readings, scaled 0–100.
// Uninitialized RSI readings never enter the rolling window, so the first textbook value appears on input
// (period + 1) + (lookback - 1) = period + lookback. A flat RSI window reports 50.
public class StochasticRelativeStrengthIndexTests
{
    [Fact]
    public void Values_match_the_independently_derived_starter_example()
    {
        // RSI period = 2, range lookback = 3, closes: 10, 12, 10, 14, 12, 13.
        //
        // Close 1 (10): reference close only; RSI not initialized.
        // Close 2 (12): change +2 (gain 2, loss 0); 1 of 2 changes seen; RSI not initialized.
        // Close 3 (10): change -2 (gain 0, loss 2); Wilder seed sums: gainSum = 2, lossSum = 2 -> RSI = 50.
        //               Window [50] (1 of 3) -> StochRSI not initialized.
        // Close 4 (14): change +4; Wilder sums: gainSum = 2 - 2/2 + 4 = 5, lossSum = 2 - 2/2 + 0 = 1 -> RSI = 500/6 = 250/3.
        //               Window [50, 250/3] (2 of 3) -> StochRSI not initialized.
        // Close 5 (12): change -2; Wilder sums: gainSum = 5 - 5/2 + 0 = 5/2, lossSum = 1 - 1/2 + 2 = 5/2 -> RSI = 50.
        //               Window [50, 250/3, 50] (3 of 3, full): min = 50, max = 250/3 -> StochRSI = (50 - 50) / (100/3) * 100 = 0.
        // Close 6 (13): change +1; Wilder sums: gainSum = 5/2 - 5/4 + 1 = 9/4, lossSum = 5/2 - 5/4 + 0 = 5/4 -> RSI = 9/14 * 100 = 450/7.
        //               Window [250/3, 50, 450/7]: min = 50, max = 250/3, range = 100/3,
        //               current - min = 450/7 - 50 = 100/7 -> StochRSI = (100/7) / (100/3) * 100 = 300/7.
        StochasticRelativeStrengthIndex stochRsi = new(period: 2, lookback: 3);
        decimal[] closes = [10m, 12m, 10m, 14m, 12m, 13m];

        for (int i = 0; i < 4; i++)
        {
            stochRsi.UpdateRaw(closes[i]);
            Assert.True(stochRsi.HasInputs);
            Assert.False(stochRsi.IsInitialized, $"after close {i + 1}");
            Assert.Equal(0m, stochRsi.Value);
        }

        stochRsi.UpdateRaw(closes[4]);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(50m, stochRsi.Rsi);
        Assert.Equal(0m, stochRsi.Value);

        stochRsi.UpdateRaw(closes[5]);
        Assert.True(stochRsi.IsInitialized);
        Check.Close(450m / 7m, stochRsi.Rsi);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(5, 5)]
    [InlineData(14, 14)]
    [InlineData(14, 3)]
    [InlineData(3, 10)]
    [InlineData(1, 4)]
    public void Values_match_exact_rational_Wilder_arithmetic_across_long_series(int period, int lookback)
    {
        foreach (decimal[] closes in new[] { Series.Closes, Series.StockChartsCloses })
        {
            (decimal?[] expectedStoch, decimal?[] expectedRsi) = ExactRationalStochRsi(closes, period, lookback);
            StochasticRelativeStrengthIndex stochRsi = new(period, lookback);

            for (int i = 0; i < closes.Length; i++)
            {
                stochRsi.UpdateRaw(closes[i]);
                Assert.Equal(expectedStoch[i].HasValue, stochRsi.IsInitialized);
                if (expectedRsi[i] is { } wantRsi)
                {
                    Check.Close(wantRsi, stochRsi.Rsi, because: $"RSI({period}) at index {i}");
                }
                else
                {
                    Assert.Equal(0m, stochRsi.Rsi);
                }

                if (expectedStoch[i] is { } wantStoch)
                {
                    Check.Close(wantStoch, stochRsi.Value, because: $"STOCHRSI({period},{lookback}) at index {i}");
                }
                else
                {
                    Assert.Equal(0m, stochRsi.Value);
                }
            }
        }
    }

    [Fact]
    public void Seeding_RSI_readings_never_enter_the_rolling_window()
    {
        // Construct a sequence where the uninitialized first move is an extreme spike (+100) followed by a -100 drop,
        // so after 2 moves (RSI period 2) initialized RSI starts at 50, then rises slightly to 60.
        // If the uninitialized 1-move RSI (100) had entered a 2-bar lookback window, [100, 50] then [50, 60] would
        // report initialized a bar early and distort the range.
        StochasticRelativeStrengthIndex stochRsi = new(period: 2, lookback: 2);

        stochRsi.UpdateRaw(100m);
        stochRsi.UpdateRaw(200m); // +100, uninitialized RSI would be 100
        stochRsi.UpdateRaw(100m); // -100, first initialized RSI = 50 (window has 1 element, not 2)
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(50m, stochRsi.Rsi);
        Assert.Equal(0m, stochRsi.Value);

        stochRsi.UpdateRaw(150m); // +50 -> Wilder sums: gainSum = 100 - 50 + 50 = 100, lossSum = 100 - 50 = 50 -> RSI = 200/3
        Assert.True(stochRsi.IsInitialized);
        Check.Close(200m / 3m, stochRsi.Rsi);
        Assert.Equal(100m, stochRsi.Value); // window is [50, 200/3], current is the maximum -> 100 (would be < 100 if 100 leaked in)
    }

    [Fact]
    public void Flat_RSI_windows_report_the_50_midpoint()
    {
        // 1. Constant prices: Wilder RSI has zero losses and stays pinned at 100 -> flat RSI range -> 50.
        StochasticRelativeStrengthIndex flat = new(period: 3, lookback: 4);
        for (int i = 0; i < 10; i++)
        {
            flat.UpdateRaw(42m);
        }

        Assert.True(flat.IsInitialized);
        Assert.Equal(100m, flat.Rsi);
        Assert.Equal(50m, flat.Value);

        // 2. Strictly rising prices: Wilder RSI stays pinned at 100 -> flat RSI range -> 50.
        StochasticRelativeStrengthIndex rising = new(period: 3, lookback: 4);
        for (int i = 1; i <= 10; i++)
        {
            rising.UpdateRaw(i * 10m);
        }

        Assert.True(rising.IsInitialized);
        Assert.Equal(100m, rising.Rsi);
        Assert.Equal(50m, rising.Value);

        // 3. Strictly falling prices: Wilder RSI stays pinned at 0 -> flat RSI range -> 50.
        StochasticRelativeStrengthIndex falling = new(period: 3, lookback: 4);
        for (int i = 10; i >= 1; i--)
        {
            falling.UpdateRaw(i * 10m);
        }

        Assert.True(falling.IsInitialized);
        Assert.Equal(0m, falling.Rsi);
        Assert.Equal(50m, falling.Value);

        // 4. Lookback of 1: every single-element window has highest == lowest -> always 50 once initialized.
        StochasticRelativeStrengthIndex unitLookback = new(period: 2, lookback: 1);
        foreach (decimal close in new[] { 10m, 13m, 11m, 15m, 9m })
        {
            unitLookback.UpdateRaw(close);
            if (unitLookback.IsInitialized)
            {
                Assert.Equal(50m, unitLookback.Value);
            }
        }

        Assert.True(unitLookback.IsInitialized);
    }

    [Fact]
    public void Highest_RSI_in_window_gives_100_lowest_gives_0_and_all_outputs_stay_in_bounds()
    {
        StochasticRelativeStrengthIndex stochRsi = new(period: 3, lookback: 5);
        bool sawZero = false;
        bool sawHundred = false;

        foreach (decimal close in Series.Closes)
        {
            stochRsi.UpdateRaw(close);
            Assert.InRange(stochRsi.Value, 0m, 100m);
            Assert.InRange(stochRsi.Rsi, 0m, 100m);
            if (stochRsi.IsInitialized)
            {
                sawZero |= stochRsi.Value == 0m;
                sawHundred |= stochRsi.Value == 100m;
            }
        }

        Assert.True(sawZero, "expected at least one new 5-bar RSI low");
        Assert.True(sawHundred, "expected at least one new 5-bar RSI high");
    }

    [Fact]
    public void Bars_trades_and_selected_quote_sides_drive_the_same_calculation()
    {
        StochasticRelativeStrengthIndex fromBars = new(2, 2);
        StochasticRelativeStrengthIndex fromTrades = new(2, 2);
        StochasticRelativeStrengthIndex fromAskQuotes = new(2, 2, PriceType.Ask);

        decimal[] prices = [100m, 104m, 101m, 106m, 103m];
        foreach (decimal p in prices)
        {
            fromBars.Update(Make.Bar(high: p + 5m, low: p - 5m, close: p));
            fromTrades.Update(Make.Trade(p));
            fromAskQuotes.Update(Make.Quote(bid: p - 2m, ask: p));
        }

        Assert.True(fromBars.IsInitialized);
        Assert.Equal(fromBars.Value, fromTrades.Value);
        Assert.Equal(fromBars.Value, fromAskQuotes.Value);
        Assert.Equal(fromBars.Rsi, fromAskQuotes.Rsi);
    }

    [Fact]
    public void Factory_creation_and_naming_are_invariant_under_comma_decimal_culture()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = comma;
            Assert.Equal("2,5", 2.5m.ToString(CultureInfo.CurrentCulture));
            BuiltinIndicatorFactory factory = new();
            IIndicator indicator = factory.Create("stochrsi", new Dictionary<string, string>
            {
                ["period"] = "2",
                ["lookback"] = "3",
                ["priceType"] = "Mid",
            });

            StochasticRelativeStrengthIndex typed = Assert.IsType<StochasticRelativeStrengthIndex>(indicator);
            Assert.Equal("STOCHRSI(2,3)", typed.Name);
            Assert.Equal(2, typed.Period);
            Assert.Equal(3, typed.Lookback);
            Assert.Equal(PriceType.Mid, typed.PriceType);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData(0, 14)]
    [InlineData(-2, 14)]
    [InlineData(14, 0)]
    [InlineData(14, -5)]
    public void Any_period_or_lookback_below_one_is_rejected(int period, int lookback)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new StochasticRelativeStrengthIndex(period, lookback));
    }

    [Fact]
    public void Flat_tail_after_non_trivial_RSI_preserves_ratio_and_reports_50()
    {
        // Moves +3 then -6 yield an irrational-looking repeating decimal RSI = 100/3.
        // A long flat stretch afterwards decays both Wilder averages together without losing their ratio;
        // once the rolling window holds only flat bars, highestRsi == lowestRsi and StochRSI must report 50
        // rather than amplifying decimal-tail rounding noise into 0 or 100.
        const int lookback = 5;
        StochasticRelativeStrengthIndex stochRsi = new(period: 2, lookback: lookback);
        stochRsi.UpdateRaw(50m);
        stochRsi.UpdateRaw(53m);
        stochRsi.UpdateRaw(47m);
        Check.Close(100m / 3m, stochRsi.Rsi);

        for (int i = 0; i < lookback + 10; i++)
        {
            stochRsi.UpdateRaw(47m);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(100m / 3m, stochRsi.Rsi);
        Assert.Equal(50m, stochRsi.Value);
    }

    [Fact]
    public void Invalid_factory_parameter_strings_are_rejected()
    {
        BuiltinIndicatorFactory factory = new();

        Assert.Throws<ArgumentException>(() => factory.Create("STOCHRSI", new Dictionary<string, string> { ["lookback"] = "abc" }));
        Assert.Throws<ArgumentException>(() => factory.Create("STOCHRSI", new Dictionary<string, string> { ["lookback"] = "2.5" }));
        Assert.Throws<ArgumentException>(() => factory.Create("STOCHRSI", new Dictionary<string, string> { ["period"] = "1,5" }));
        Assert.Throws<ArgumentException>(() => factory.Create("STOCHRSI", new Dictionary<string, string> { ["priceType"] = "Bogus" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("STOCHRSI", new Dictionary<string, string> { ["lookback"] = "0" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("STOCHRSI", new Dictionary<string, string> { ["period"] = "0" }));
    }

    [Fact]
    public void Reset_clears_Wilder_state_and_rolling_RSI_extremes()
    {
        StochasticRelativeStrengthIndex stochRsi = new(period: 2, lookback: 3);
        foreach (decimal spike in new[] { 1000m, 500m, 200m, 900m, 100m, 800m })
        {
            stochRsi.UpdateRaw(spike);
        }

        Assert.True(stochRsi.IsInitialized);
        stochRsi.Reset();

        Assert.False(stochRsi.HasInputs);
        Assert.False(stochRsi.IsInitialized);
        Assert.Equal(0m, stochRsi.Rsi);
        Assert.Equal(0m, stochRsi.Value);

        foreach (decimal close in new[] { 10m, 12m, 10m, 14m, 12m, 13m })
        {
            stochRsi.UpdateRaw(close);
        }

        Assert.True(stochRsi.IsInitialized);
        Check.Close(300m / 7m, stochRsi.Value);
    }

    /// <summary>
    /// Infinite-precision rational reference using <see cref="BigInteger"/> numerators and denominators,
    /// completely independent of <see cref="RelativeStrengthIndex"/> and <see cref="RollingWindow"/>.
    /// </summary>
    private static (decimal?[] StochRsi, decimal?[] Rsi) ExactRationalStochRsi(IReadOnlyList<decimal> prices, int period, int lookback)
    {
        decimal?[] stochOut = new decimal?[prices.Count];
        decimal?[] rsiOut = new decimal?[prices.Count];
        BigRational[] rationalRsi = new BigRational[prices.Count];
        bool[] hasRsi = new bool[prices.Count];

        BigRational avgGain = BigRational.Zero;
        BigRational avgLoss = BigRational.Zero;
        BigRational n = BigRational.FromInt(period);
        BigRational nMinusOne = BigRational.FromInt(period - 1);
        BigRational hundred = BigRational.FromInt(100);
        BigRational fifty = BigRational.FromInt(50);

        for (int i = 1; i < prices.Count; i++)
        {
            BigRational change = BigRational.FromDecimal(prices[i]) - BigRational.FromDecimal(prices[i - 1]);
            BigRational gain = change.CompareTo(BigRational.Zero) > 0 ? change : BigRational.Zero;
            BigRational loss = change.CompareTo(BigRational.Zero) < 0 ? -change : BigRational.Zero;

            if (i < period)
            {
                avgGain += gain;
                avgLoss += loss;
                continue;
            }

            if (i == period)
            {
                avgGain = (avgGain + gain) / n;
                avgLoss = (avgLoss + loss) / n;
            }
            else
            {
                avgGain = (avgGain * nMinusOne + gain) / n;
                avgLoss = (avgLoss * nMinusOne + loss) / n;
            }

            BigRational rsi = avgLoss.IsZero ? hundred : (avgGain * hundred) / (avgGain + avgLoss);
            rationalRsi[i] = rsi;
            hasRsi[i] = true;
            rsiOut[i] = rsi.ToDecimal();

            if (i >= period + lookback - 1)
            {
                BigRational highest = rationalRsi[i];
                BigRational lowest = rationalRsi[i];
                for (int j = i - lookback + 1; j < i; j++)
                {
                    Assert.True(hasRsi[j]);
                    if (rationalRsi[j].CompareTo(highest) > 0)
                    {
                        highest = rationalRsi[j];
                    }

                    if (rationalRsi[j].CompareTo(lowest) < 0)
                    {
                        lowest = rationalRsi[j];
                    }
                }

                BigRational range = highest - lowest;
                BigRational stoch = range.IsZero ? fifty : ((rsi - lowest) * hundred) / range;
                stochOut[i] = stoch.ToDecimal();
            }
        }

        return (stochOut, rsiOut);
    }

    private readonly struct BigRational : IComparable<BigRational>
    {
        public static readonly BigRational Zero = new(BigInteger.Zero, BigInteger.One);

        private readonly BigInteger _num;
        private readonly BigInteger _den;

        private BigRational(BigInteger num, BigInteger den)
        {
            if (den.IsZero)
            {
                throw new DivideByZeroException();
            }

            if (den.Sign < 0)
            {
                num = -num;
                den = -den;
            }

            if (num.IsZero)
            {
                _num = BigInteger.Zero;
                _den = BigInteger.One;
            }
            else
            {
                BigInteger gcd = BigInteger.GreatestCommonDivisor(BigInteger.Abs(num), den);
                _num = num / gcd;
                _den = den / gcd;
            }
        }

        public bool IsZero => _num.IsZero;

        public static BigRational FromInt(int value) => new(value, BigInteger.One);

        public static BigRational FromDecimal(decimal value)
        {
            int[] bits = decimal.GetBits(value);
            BigInteger mantissa = ((BigInteger)(uint)bits[2] << 64)
                | ((BigInteger)(uint)bits[1] << 32)
                | (uint)bits[0];
            if ((bits[3] & int.MinValue) != 0)
            {
                mantissa = -mantissa;
            }

            int scale = (bits[3] >> 16) & 0x7F;
            return new BigRational(mantissa, BigInteger.Pow(10, scale));
        }

        public static BigRational operator +(BigRational a, BigRational b) =>
            new(a._num * b._den + b._num * a._den, a._den * b._den);

        public static BigRational operator -(BigRational a, BigRational b) =>
            new(a._num * b._den - b._num * a._den, a._den * b._den);

        public static BigRational operator -(BigRational a) => new(-a._num, a._den);

        public static BigRational operator *(BigRational a, BigRational b) =>
            new(a._num * b._num, a._den * b._den);

        public static BigRational operator /(BigRational a, BigRational b) =>
            new(a._num * b._den, a._den * b._num);

        public int CompareTo(BigRational other) => (_num * other._den).CompareTo(other._num * _den);

        public decimal ToDecimal()
        {
            if (_num.IsZero)
            {
                return 0m;
            }

            BigInteger absNum = BigInteger.Abs(_num);
            BigInteger den = _den;
            for (int scale = 28; scale >= 0; scale--)
            {
                BigInteger scaled = absNum * BigInteger.Pow(10, scale);
                BigInteger q = BigInteger.DivRem(scaled, den, out BigInteger rem);
                int half = (rem * 2).CompareTo(den);
                if (half > 0 || (half == 0 && !q.IsEven))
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

            throw new OverflowException("Rational value overflows decimal.");
        }
    }
}
