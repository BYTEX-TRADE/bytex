using System.Globalization;
using System.Numerics;
using Bytex.Core.Indicators;
using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX: 1-bar percentage change in the third of three equal-period EMAs using the engine's first-value EMA seed.
// Warm-up completes on input (period + 1), comparing two consecutive initialized third-stage EMA values.
public class TrixTests
{
    [Fact]
    public void Period_three_seven_eights_then_sixteen_gives_twelve_point_five()
    {
        // Period 3 -> alpha = 2 / (3 + 1) = 0.5.
        // After seven closes of 8, EMA1 = EMA2 = EMA3 = 8.
        // On close 16: EMA1 = 12, EMA2 = 10, EMA3 = 9; previous EMA3 = 8 -> 100 * (9 / 8 - 1) = 12.5.
        Trix trix = new(3);

        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
            if (i < 3)
            {
                Assert.False(trix.IsInitialized, $"input #{i + 1}");
            }
            else
            {
                Assert.True(trix.IsInitialized, $"input #{i + 1}");
                Assert.Equal(0m, trix.Value);
            }
        }

        trix.UpdateRaw(16m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(15)]
    public void Values_match_an_independent_exact_rational_oracle(int period)
    {
        decimal[] closes = Series.Closes;
        ExactRational[] ema1 = RationalEma(closes, period);
        ExactRational[] ema2 = RationalEma(ema1, period);
        ExactRational[] ema3 = RationalEma(ema2, period);

        Trix trix = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);

            bool expectedInit = i >= period;
            Assert.Equal(expectedInit, trix.IsInitialized);

            if (expectedInit)
            {
                ExactRational prev = ema3[i - 1];
                decimal expected = prev.IsZero
                    ? 0m
                    : ((ema3[i] - prev) / prev * ExactRational.FromInt(100)).ToDecimal();
                // Decimal EMA rounds at ~28 significant digits per stage, so a tighter 1e-18 bound verifies parity.
                Check.Close(expected, trix.Value, 0.000000000000000001m, because: $"period={period}, index={i}");
            }
            else
            {
                Assert.Equal(0m, trix.Value);
            }
        }
    }

    [Fact]
    public void Period_one_matches_one_bar_rate_of_change()
    {
        // With period 1, alpha = 1, so EMA1 = EMA2 = EMA3 = input and TRIX reduces to 1-period ROC.
        decimal[] inputs = [50m, 75m, 75m, 30m, 45m];
        Trix trix = new(1);
        RateOfChange roc = new(1);

        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            roc.UpdateRaw(inputs[i]);

            Assert.Equal(roc.IsInitialized, trix.IsInitialized);
            Assert.Equal(roc.Value, trix.Value);
        }
    }

    [Fact]
    public void A_constant_series_produces_zero()
    {
        Trix trix = new(5);

        for (int i = 0; i < 20; i++)
        {
            trix.UpdateRaw(42.5m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void Zero_previous_ema3_reports_zero_without_throwing_or_uninitializing()
    {
        Trix trix = new(1);

        trix.UpdateRaw(0m);
        Assert.False(trix.IsInitialized);

        // Previous EMA3 is 0 -> percentage change is undefined -> convention reports 0 and stays initialized.
        trix.UpdateRaw(10m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        // Next step has previous EMA3 = 10 -> 100 * (15 - 10) / 10 = 50.
        trix.UpdateRaw(15m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(50m, trix.Value);

        // Returning through zero after already being initialized keeps IsInitialized true.
        trix.UpdateRaw(0m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(-100m, trix.Value);

        trix.UpdateRaw(20m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-15)]
    public void Period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(period));
    }

    [Fact]
    public void Quote_and_trade_inputs_respect_price_type()
    {
        Trix bidTrix = new(1, PriceType.Bid);
        bidTrix.Update(Make.Quote(bid: 100m, ask: 102m));
        bidTrix.Update(Make.Quote(bid: 110m, ask: 120m));
        Assert.Equal(10m, bidTrix.Value);

        Trix tradeTrix = new(1);
        tradeTrix.Update(Make.Trade(price: 200m));
        tradeTrix.Update(Make.Trade(price: 250m));
        Assert.Equal(25m, tradeTrix.Value);
    }

    [Fact]
    public void Factory_creates_trix_with_default_and_custom_parameters()
    {
        BuiltinIndicatorFactory factory = new();

        IIndicator defaultInd = factory.Create("TRIX", new Dictionary<string, string>());
        Trix trixDefault = Assert.IsType<Trix>(defaultInd);
        Assert.Equal(Trix.DefaultPeriod, trixDefault.Period);
        Assert.Equal("TRIX(15)", trixDefault.Name);

        IIndicator customInd = factory.Create("trix", new Dictionary<string, string>
        {
            ["period"] = "3",
            ["priceType"] = "Bid",
        });
        Trix trixCustom = Assert.IsType<Trix>(customInd);
        Assert.Equal(3, trixCustom.Period);
        Assert.Equal(PriceType.Bid, trixCustom.PriceType);
        Assert.Equal("TRIX(3)", trixCustom.Name);
    }

    [Fact]
    public void Reset_clears_all_three_ema_stages_and_replays_identically()
    {
        Trix trix = new(3);
        decimal[] firstPass = new decimal[8];
        decimal[] inputs = [8m, 8m, 8m, 8m, 8m, 8m, 8m, 16m];

        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            firstPass[i] = trix.Value;
        }

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            Assert.Equal(firstPass[i], trix.Value);
        }

        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void Hostile_comma_culture_produces_identical_name_factory_parse_and_value()
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        CultureInfo previousUiCulture = CultureInfo.CurrentUICulture;
        CultureInfo hostile = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        hostile.NumberFormat.NumberDecimalSeparator = ",";
        hostile.NumberFormat.NumberGroupSeparator = ".";
        hostile.NumberFormat.NegativeSign = "~";

        try
        {
            CultureInfo.CurrentCulture = hostile;
            CultureInfo.CurrentUICulture = hostile;

            Assert.Equal("0,5", 0.5m.ToString(CultureInfo.CurrentCulture));

            BuiltinIndicatorFactory factory = new();
            Trix trix = Assert.IsType<Trix>(factory.Create("TRIX", new Dictionary<string, string> { ["period"] = "3" }));
            Assert.Equal("TRIX(3)", trix.Name);

            for (int i = 0; i < 7; i++)
            {
                trix.UpdateRaw(8m);
            }

            trix.UpdateRaw(16m);
            Assert.Equal(12.5m, trix.Value);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }

    private static ExactRational[] RationalEma(IReadOnlyList<decimal> values, int period) =>
        RationalEma(values.Select(ExactRational.FromDecimal).ToArray(), period);

    private static ExactRational[] RationalEma(IReadOnlyList<ExactRational> values, int period)
    {
        ExactRational alpha = new(2, period + 1);
        ExactRational oneMinusAlpha = ExactRational.FromInt(1) - alpha;
        ExactRational[] result = new ExactRational[values.Count];
        for (int i = 0; i < values.Count; i++)
        {
            result[i] = i == 0 ? values[0] : alpha * values[i] + oneMinusAlpha * result[i - 1];
        }

        return result;
    }

    /// <summary>
    /// Exact arbitrary-precision rational number backed by <see cref="BigInteger"/> so the test oracle has zero
    /// intermediate rounding across all three EMA cascades.
    /// </summary>
    private readonly struct ExactRational
    {
        private readonly BigInteger _num;
        private readonly BigInteger _den;

        public ExactRational(BigInteger num, BigInteger den)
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

            BigInteger gcd = BigInteger.GreatestCommonDivisor(BigInteger.Abs(num), den);
            _num = num / gcd;
            _den = den / gcd;
        }

        public bool IsZero => _num.IsZero;

        public static ExactRational FromInt(int value) => new(value, BigInteger.One);

        public static ExactRational FromDecimal(decimal value)
        {
            int[] bits = decimal.GetBits(value);
            byte scale = (byte)((bits[3] >> 16) & 0x7F);
            bool negative = (bits[3] & unchecked((int)0x80000000)) != 0;
            BigInteger mantissa =
                (BigInteger)(uint)bits[0]
                | ((BigInteger)(uint)bits[1] << 32)
                | ((BigInteger)(uint)bits[2] << 64);
            if (negative)
            {
                mantissa = -mantissa;
            }

            return new ExactRational(mantissa, BigInteger.Pow(10, scale));
        }

        public static ExactRational operator +(ExactRational a, ExactRational b) =>
            new(a._num * b._den + b._num * a._den, a._den * b._den);

        public static ExactRational operator -(ExactRational a, ExactRational b) =>
            new(a._num * b._den - b._num * a._den, a._den * b._den);

        public static ExactRational operator *(ExactRational a, ExactRational b) =>
            new(a._num * b._num, a._den * b._den);

        public static ExactRational operator /(ExactRational a, ExactRational b) =>
            new(a._num * b._den, a._den * b._num);

        public decimal ToDecimal()
        {
            const int Scale = 24;
            BigInteger scaled = BigInteger.Abs(_num) * BigInteger.Pow(10, Scale);
            BigInteger quotient = BigInteger.DivRem(scaled, _den, out BigInteger rem);
            if (rem * 2 >= _den)
            {
                quotient++;
            }

            decimal magnitude = (decimal)quotient / 1_000_000_000_000_000_000_000_000m;
            return _num.Sign < 0 ? -magnitude : magnitude;
        }
    }
}
