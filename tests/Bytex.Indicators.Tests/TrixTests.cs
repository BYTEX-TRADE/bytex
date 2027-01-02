using System.Globalization;
using System.Numerics;
using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = 100 * (EMA3[t] / EMA3[t-1] - 1), where EMA1, EMA2 and EMA3 share a period and the engine's
// first-value seed. The first valid observation is input period + 1. A zero previous EMA3 is undefined.
public class TrixTests
{
    [Fact]
    public void The_specification_vector_is_twelve_point_five()
    {
        // Period 3, alpha = 1/2. Seven closes of 8 leave every EMA at 8. The eighth close of 16:
        // EMA1 = 12, EMA2 = 10, EMA3 = 9, previous EMA3 = 8, TRIX = 100 * (9/8 - 1) = 12.5.
        Trix trix = new(3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        trix.UpdateRaw(16m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table_of_exact_fractions()
    {
        // Period 2, alpha = 2/3. Fractions below are the textbook cascade, not a run of the engine.
        // t  x  EMA1    EMA2    EMA3     TRIX
        // 1  1  1       1       1        (warming)
        // 2  2  5/3     13/9    35/27    (warming: third EMA has not yet filled)
        // 3  3  23/9    59/27   17/9     100 * ((17/9) / (35/27) - 1) = 320/7
        // 4  4  95/27   83/27   217/81   100 * ((217/81) / (17/9) - 1) = 6400/153
        // 5  5  365/81  979/243 2609/729 100 * ((2609/729) / (217/81) - 1) = 65600/1953
        Trix trix = new(2);
        decimal[] inputs = [1m, 2m, 3m, 4m, 5m];
        decimal[] want = [320m / 7m, 6400m / 153m, 65600m / 1953m];

        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            if (i < 2)
            {
                Assert.False(trix.IsInitialized, $"input #{i + 1}");
                Assert.Equal(0m, trix.Value);
            }
            else
            {
                Assert.True(trix.IsInitialized, $"input #{i + 1}");
                Check.Close(want[i - 2], trix.Value, because: $"input #{i + 1}");
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(15)]
    public void Values_match_an_independent_rational_oracle_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = RationalTrix.Compute(closes, period);
        Trix trix = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, trix.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, trix.Value, because: $"index {i}");
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(15)]
    public void Values_match_the_naive_decimal_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.Trix(closes, period);
        Trix trix = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, trix.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, trix.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void A_period_of_one_matches_rate_of_change_of_one()
    {
        decimal[] closes = [50m, 75m, 75m, 30m, 45m];
        Trix trix = new(1);
        RateOfChange roc = new(1);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            roc.UpdateRaw(closes[i]);
            Assert.Equal(roc.IsInitialized, trix.IsInitialized);
            if (roc.IsInitialized)
            {
                Assert.Equal(roc.Value, trix.Value);
            }
        }
    }

    [Fact]
    public void A_constant_series_gives_zero()
    {
        Trix trix = new(4);
        for (int i = 0; i < 12; i++)
        {
            trix.UpdateRaw(19.99m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void Warm_up_reports_zero_until_period_plus_one_inputs()
    {
        Trix trix = new(3);

        for (int i = 1; i <= 3; i++)
        {
            trix.UpdateRaw(8m);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized, $"after {i} inputs");
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(8m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void A_zero_previous_third_ema_does_not_initialize_the_indicator()
    {
        // Period 1 makes every EMA the identity, so a zero previous price is a zero previous EMA3.
        Trix trix = new(1);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(10m);

        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(20m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(100m, trix.Value);
    }

    [Fact]
    public void A_zero_previous_third_ema_drops_readiness_and_then_recovers()
    {
        Trix trix = new(1);
        trix.UpdateRaw(6m);
        trix.UpdateRaw(0m);
        Assert.True(trix.IsInitialized);

        trix.UpdateRaw(12m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(18m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(50m, trix.Value);
    }

    [Fact]
    public void Reset_replays_the_same_values()
    {
        decimal[] closes = Series.Closes;
        Trix trix = new(5);
        List<(bool Ready, decimal Value)> first = [];
        foreach (decimal close in closes)
        {
            trix.UpdateRaw(close);
            first.Add((trix.IsInitialized, trix.Value));
        }

        trix.Reset();
        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            Assert.Equal(first[i].Ready, trix.IsInitialized);
            Assert.Equal(first[i].Value, trix.Value);
        }
    }

    [Theory]
    [InlineData(PriceType.Last, 100)]
    [InlineData(PriceType.Bid, 99)]
    [InlineData(PriceType.Ask, 101)]
    [InlineData(PriceType.Mid, 100)]
    public void Quotes_contribute_the_configured_side(PriceType priceType, int expectedSeed)
    {
        Trix trix = new(1, priceType);
        trix.Update(Make.Quote(bid: 99m, ask: 101m));
        Assert.False(trix.IsInitialized);

        trix.Update(Make.Quote(bid: 99m, ask: 101m));
        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        Trix moved = new(1, priceType);
        moved.Update(Make.Quote(bid: 99m, ask: 101m));
        decimal nextBid = priceType == PriceType.Ask ? 99m : 2m * expectedSeed;
        decimal nextAsk = priceType == PriceType.Bid ? 101m : 2m * expectedSeed;
        if (priceType is PriceType.Last or PriceType.Mid)
        {
            nextBid = 198m;
            nextAsk = 202m;
        }

        moved.Update(Make.Quote(bid: nextBid, ask: nextAsk));
        Assert.Equal(100m, moved.Value);
    }

    [Fact]
    public void Bars_and_trades_contribute_close_and_price()
    {
        Trix fromBar = new(1);
        fromBar.Update(Make.Bar(10m, 10m, 10m));
        fromBar.Update(Make.Bar(12m, 12m, 12m));
        Assert.Equal(20m, fromBar.Value);

        Trix fromTrade = new(1);
        fromTrade.Update(Make.Trade(200m));
        fromTrade.Update(Make.Trade(250m));
        Assert.Equal(25m, fromTrade.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-25)]
    public void A_period_below_one_is_rejected(int period)
    {
        ArgumentOutOfRangeException error = Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(period));
        Assert.Equal("period", error.ParamName);
    }

    [Fact]
    public void The_default_period_is_fifteen()
    {
        Trix trix = new();
        Assert.Equal(15, trix.Period);
        Assert.Equal(15, Trix.DefaultPeriod);
        Assert.Equal("TRIX(15)", trix.Name);
    }

    [Fact]
    public void The_factory_builds_trix_with_period_and_price_type()
    {
        BuiltinIndicatorFactory factory = new();
        Trix defaults = Assert.IsType<Trix>(factory.Create("TRIX", new Dictionary<string, string>()));
        Assert.Equal("TRIX(15)", defaults.Name);

        Trix custom = Assert.IsType<Trix>(factory.Create("trix", new Dictionary<string, string>
        {
            ["period"] = "3",
            ["priceType"] = "Ask",
        }));
        Assert.Equal("TRIX(3)", custom.Name);
        Assert.Equal(PriceType.Ask, custom.PriceType);

        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("TRIX", new Dictionary<string, string> { ["period"] = "0" }));
    }

    [Fact]
    public void The_name_is_written_with_invariant_digits_under_a_hostile_culture()
    {
        using (new CommaDecimalCulture())
        {
            Assert.Equal("0,5", 0.5m.ToString(CultureInfo.CurrentCulture));
            Assert.Equal("TRIX(15)", new Trix().Name);
            Assert.Equal("TRIX(3)", new Trix(3).Name);
        }
    }

    /// <summary>
    /// Exact rational TRIX. Each EMA is (2 * x + (period - 1) * previous) / (period + 1), seeded with the
    /// first observation. The result is converted to decimal only for the assertion.
    /// </summary>
    private static class RationalTrix
    {
        public static decimal?[] Compute(IReadOnlyList<decimal> x, int period)
        {
            Rational[] first = Ema(x.Select(Rational.FromDecimal).ToArray(), period);
            Rational[] second = Ema(first, period);
            Rational[] third = Ema(second, period);
            decimal?[] result = new decimal?[x.Count];
            for (int i = period; i < x.Count; i++)
            {
                if (!third[i - 1].IsZero)
                {
                    Rational change = (third[i] / third[i - 1] - Rational.One) * Rational.FromInt(100);
                    result[i] = change.ToDecimal();
                }
            }

            return result;
        }

        private static Rational[] Ema(Rational[] x, int period)
        {
            Rational[] result = new Rational[x.Length];
            Rational two = Rational.FromInt(2);
            Rational rest = Rational.FromInt(period - 1);
            Rational denom = Rational.FromInt(period + 1);
            for (int i = 0; i < x.Length; i++)
            {
                result[i] = i == 0 ? x[0] : (two * x[i] + rest * result[i - 1]) / denom;
            }

            return result;
        }
    }

    private readonly record struct Rational(BigInteger Numerator, BigInteger Denominator)
    {
        public static Rational One { get; } = new(1, 1);

        public bool IsZero => Numerator.IsZero;

        public static Rational FromInt(int value) => new(value, 1);

        public static Rational FromDecimal(decimal value)
        {
            int[] bits = decimal.GetBits(value);
            BigInteger unscaled = (uint)bits[0] | ((BigInteger)(uint)bits[1] << 32) | ((BigInteger)(uint)bits[2] << 64);
            if (value < 0m)
            {
                unscaled = -unscaled;
            }

            int scale = (bits[3] >> 16) & 0x7F;
            return new Rational(unscaled, BigInteger.Pow(10, scale)).Reduced();
        }

        public decimal ToDecimal()
        {
            Rational r = Reduced();
            bool negative = r.Numerator.Sign < 0;
            BigInteger numerator = BigInteger.Abs(r.Numerator);
            BigInteger denominator = r.Denominator;
            const int scale = 28;
            BigInteger scaled = numerator * BigInteger.Pow(10, scale);
            BigInteger quotient = BigInteger.DivRem(scaled, denominator, out BigInteger remainder);
            int half = (2 * remainder).CompareTo(denominator);
            if (half > 0 || (half == 0 && !quotient.IsEven))
            {
                quotient++;
            }

            decimal value = (decimal)quotient / 10000000000000000000000000000m;
            return negative ? -value : value;
        }

        public static Rational operator +(Rational a, Rational b) =>
            new Rational(a.Numerator * b.Denominator + b.Numerator * a.Denominator, a.Denominator * b.Denominator).Reduced();

        public static Rational operator -(Rational a, Rational b) =>
            new Rational(a.Numerator * b.Denominator - b.Numerator * a.Denominator, a.Denominator * b.Denominator).Reduced();

        public static Rational operator *(Rational a, Rational b) =>
            new Rational(a.Numerator * b.Numerator, a.Denominator * b.Denominator).Reduced();

        public static Rational operator /(Rational a, Rational b) =>
            new Rational(a.Numerator * b.Denominator, a.Denominator * b.Numerator).Reduced();

        private Rational Reduced()
        {
            if (Denominator.IsZero)
            {
                throw new DivideByZeroException();
            }

            BigInteger gcd = BigInteger.GreatestCommonDivisor(Numerator, Denominator);
            BigInteger n = Numerator / gcd;
            BigInteger d = Denominator / gcd;
            return d.Sign < 0 ? new Rational(-n, -d) : new Rational(n, d);
        }
    }
}
