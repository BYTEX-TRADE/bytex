using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX (Hutson, 1983) = 100 * (E3[t] - E3[t-1]) / E3[t-1], where E3 is an EMA of an EMA of an EMA, all three with the
// same period N and alpha = 2 / (N + 1). Every stage follows the engine's EMA convention, seeded with the first value
// like pandas ewm(adjust=False), so these are the values of that convention. TA-Lib seeds its EMA with an SMA and starts
// TRIX later; its values differ during the warm-up and converge afterwards.
//
// The change compares two third-stage values that have each seen N inputs, so the first valid observation is input N + 1.
//
// The expected values on the published closes were not produced by this code. The exact ones come from rational
// arithmetic (Python fractions.Fraction) applied to the definition above. The pandas ones come from
// s.ewm(span=N, adjust=False).mean() applied three times, then .pct_change() * 100 (pandas 3.1.2, float64).
// The script that prints both is in the pull request that added this file.
public class TrixTests
{
    // Index into Series.StockChartsCloses -> TRIX(N), exact to 24 decimals.
    private static readonly decimal[] ExactTrix3 =
    [
        -0.231851598035233480150089m, -0.088352786229559883264226m, 0.171938186597521483996426m,
        0.370747433223441591330504m, 0.507509408821705878318944m, 0.620451784221768812221649m,
        0.660886829984833647999631m, 0.535259382255045885022843m, 0.423447592156790144373629m,
        0.201352064010156107257660m, 0.234697192285522811415984m, 0.253342456053995015430188m,
        0.152871325285234008420925m, 0.077024455601564290521946m, 0.135463195137657177176447m,
        0.112937725369843171391956m, -0.079222936007725989325886m, -0.032596828850616269467471m,
        0.035512544361960619168196m, -0.078203887087694344424424m, 0.052094208208347011696308m,
        -0.039971906323368835193812m,
    ];

    private static readonly decimal[] ExactTrix5 =
    [
        -0.005357517884723691084861m, 0.089633614333529192867495m, 0.190530719136736268991585m,
        0.294542502188912938375704m, 0.380868672321271644070631m, 0.409015107729796637905261m,
        0.408731112533741623443700m, 0.350272688384591974624669m, 0.331778710942632960546583m,
        0.317296154741781803283189m, 0.273087176279656576862299m, 0.223952355311493000410756m,
        0.208539517000803586664491m, 0.183925315385229882368080m, 0.109479591151451732828545m,
        0.081506891261132125389286m, 0.074693780761882193263822m, 0.029778112932774814022752m,
        0.043535157525310537111323m, 0.015718045467669379857928m,
    ];

    // Index 5 onwards: TRIX(5) from pandas, printed with repr, so every float64 round-trips exactly.
    private static readonly double[] PandasTrix5 =
    [
        -0.005357517884707619d, 0.08963361433353967d, 0.1905307191367278d,
        0.2945425021888992d, 0.3808686723212773d, 0.4090151077297932d,
        0.4087311125337445d, 0.3502726883845897d, 0.3317787109426318d,
        0.3172961547417641d, 0.2730871762796516d, 0.22395235531147417d,
        0.2085395170007942d, 0.18392531538522494d, 0.10947959115146233d,
        0.08150689126114052d, 0.07469378076188082d, 0.029778112932765666d,
        0.043535157525309565d, 0.01571804546767197d,
    ];

    public static TheoryData<int> ExactPeriods() => new() { 3, 5 };

    [Fact]
    public void The_starter_issue_example_gives_twelve_and_a_half()
    {
        // N = 3, alpha = 1/2. After seven 8s every stage is 8; the 16 moves them to 12, 10 and 9.
        // 100 * (9 - 8) / 8 = 12.5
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
    public void Values_match_a_hand_computed_table()
    {
        // N = 2, alpha = 2/3
        // x      3    6     9      6
        // EMA1   3    5     23/3   59/9
        // EMA2   3    13/3  59/9   59/9
        // EMA3   3    35/9  17/3   169/27
        // TRIX   -    -     100 * (17/3 - 35/9) / (35/9) = 320/7
        //                         100 * (169/27 - 17/3) / (17/3) = 1600/153
        Trix trix = new(2);
        trix.UpdateRaw(3m);
        trix.UpdateRaw(6m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(9m);
        Assert.True(trix.IsInitialized);
        Check.Close(320m / 7m, trix.Value);

        trix.UpdateRaw(6m);
        Check.Close(1600m / 153m, trix.Value);
    }

    [Theory]
    [MemberData(nameof(ExactPeriods))]
    public void Values_match_exact_rational_arithmetic_on_the_published_closes(int period)
    {
        decimal[] closes = Series.StockChartsCloses;
        decimal[] want = period == 3 ? ExactTrix3 : ExactTrix5;
        Assert.Equal(closes.Length - period, want.Length);
        Trix trix = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            Assert.Equal(i >= period, trix.IsInitialized);
            if (i >= period)
            {
                Check.Close(want[i - period], trix.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void Values_agree_with_pandas_on_the_published_closes()
    {
        // float64 carries about 16 significant digits, and the error of three recursions and a difference stays below 1e-12.
        decimal[] closes = Series.StockChartsCloses;
        Trix trix = new(5);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            if (i >= 5)
            {
                Check.Close((decimal)PandasTrix5[i - 5], trix.Value, 0.000000000001m, because: $"index {i}");
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(12)]
    public void Values_match_the_naive_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.Trix(closes, period);
        Trix trix = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, trix.IsInitialized);
            Check.Close(want[i] ?? 0m, trix.Value, because: $"index {i}");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(15)]
    [InlineData(50)]
    public void Five_thousand_inputs_do_not_drift_from_sixty_digit_integer_arithmetic(int period)
    {
        // The reference uses BigInteger only, so it shares neither code nor rounding with the engine's decimal EMAs.
        decimal[] prices = new decimal[5_000];
        long state = 20_261_224;
        decimal price = 100m;
        for (int i = 0; i < prices.Length; i++)
        {
            state = state * 48_271 % 2_147_483_647;
            price = Math.Max(1m, price + (state % 2_001 - 1_000) / 1_000m);
            prices[i] = price;
        }

        decimal?[] want = Reference.TrixInIntegers(prices, period);
        Trix trix = new(period);
        for (int i = 0; i < prices.Length; i++)
        {
            trix.UpdateRaw(prices[i]);
            Assert.Equal(want[i].HasValue, trix.IsInitialized);
            Check.Close(want[i] ?? 0m, trix.Value, because: $"index {i}");
        }
    }

    [Theory]
    [InlineData("100 110 121 99 60.5")]
    [InlineData("6 0 12 18 -6 -3 0 0 4")]
    public void A_period_of_one_is_the_one_input_rate_of_change(string inputs)
    {
        // alpha = 1, so every stage is the input itself, including across zero and negative prices.
        Trix trix = new(1);
        RateOfChange roc = new(1);

        foreach (decimal value in Series.Parse(inputs))
        {
            trix.UpdateRaw(value);
            roc.UpdateRaw(value);
            Assert.Equal(roc.IsInitialized, trix.IsInitialized);
            Assert.Equal(roc.Value, trix.Value);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(15)]
    public void It_becomes_initialized_on_exactly_input_N_plus_one(int period)
    {
        Trix trix = new(period);

        for (int i = 1; i <= period; i++)
        {
            trix.UpdateRaw(100m + i);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized, $"after {i} inputs");
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(200m);
        Assert.True(trix.IsInitialized);
        Assert.True(trix.Value > 0m);
    }

    [Fact]
    public void A_series_shorter_than_the_warm_up_never_reports_a_value()
    {
        Trix trix = new(Trix.DefaultPeriod);
        foreach (decimal close in Series.StockChartsCloses.Take(Trix.DefaultPeriod))
        {
            trix.UpdateRaw(close);
        }

        Assert.True(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void A_constant_series_gives_exactly_zero()
    {
        // 4/3 has no finite decimal form: a recomputed average would drift in its last digit, an unchanged one cannot.
        Trix trix = new(4);
        for (int i = 0; i < 30; i++)
        {
            trix.UpdateRaw(4m / 3m);
            Assert.Equal(0m, trix.Value);
        }

        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void A_flat_stretch_after_a_move_decays_towards_zero_without_changing_sign()
    {
        Trix trix = new(3);
        foreach (decimal v in new[] { 10m, 10m, 10m, 20m })
        {
            trix.UpdateRaw(v);
        }

        decimal last = trix.Value;
        Assert.True(last > 0m);
        for (int i = 0; i < 40; i++)
        {
            trix.UpdateRaw(20m);
            Assert.True(trix.Value > 0m, $"flat input {i + 1}");
            Assert.True(trix.Value < last || i == 0, $"flat input {i + 1}: {trix.Value} after {last}");
            last = trix.Value;
        }
    }

    [Fact]
    public void A_zero_previous_third_stage_is_not_a_reference()
    {
        // (x - 0) / 0 is undefined. N = 3: after seven zeros every stage is 0, so the first 16 cannot be measured.
        // It moves the stages to 8, 4 and 2; the next 16 moves them to 12, 8 and 5: 100 * (5 - 2) / 2 = 150.
        Trix trix = new(3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(0m);
            Assert.False(trix.IsInitialized);
        }

        trix.UpdateRaw(16m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(16m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(150m, trix.Value);
    }

    [Fact]
    public void A_third_stage_that_falls_to_zero_ends_the_value_it_had()
    {
        // N = 1: 8 -> 0 is a fall of exactly 100%. The input after it has nothing to be compared with, so the -100 must
        // not linger. From 16 to 24 there is a reference again: 100 * 8 / 16 = 50.
        Trix trix = new(1);
        trix.UpdateRaw(8m);
        trix.UpdateRaw(0m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(-100m, trix.Value);

        trix.UpdateRaw(16m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(24m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(50m, trix.Value);
    }

    [Fact]
    public void A_change_too_large_for_a_decimal_is_not_a_value()
    {
        // N = 5, alpha = 1/3. Zeros after a 16 shrink the stages by a third at a time until they reach 1e-28, the smallest
        // step a decimal has, and rounding keeps them there. Back at 16 the stages are 16/3, 16/9 and 16/27, a change of
        // about 1e30 percent, which no decimal can hold. It must not throw. The next 16 moves them to 80/9, 112/27 and
        // 16/9, which is measured normally: 100 * (16/9 - 16/27) / (16/27) = 200.
        Trix trix = new(5);
        trix.UpdateRaw(16m);
        for (int i = 0; i < 400; i++)
        {
            trix.UpdateRaw(0m);
        }

        trix.UpdateRaw(16m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(16m);
        Assert.True(trix.IsInitialized);
        Check.Close(200m, trix.Value);
    }

    [Fact]
    public void A_negative_reference_keeps_the_textbook_sign()
    {
        // As pandas pct_change and RateOfChange: a rise from -10 to -5 is 100 * 5 / -10 = -50.
        Trix trix = new(1);
        trix.UpdateRaw(-10m);
        trix.UpdateRaw(-5m);

        Assert.Equal(-50m, trix.Value);
    }

    [Theory]
    [InlineData("1000000000000")]
    [InlineData("0.00000001")]
    public void Scaling_every_price_leaves_the_value_unchanged(string factor)
    {
        // A percentage of a percentage-free ratio: quoting the same market in another unit must not change it.
        decimal k = Series.Parse(factor)[0];
        Trix plain = new(5);
        Trix scaled = new(5);

        foreach (decimal close in Series.StockChartsCloses)
        {
            plain.UpdateRaw(close);
            scaled.UpdateRaw(close * k);
            Assert.Equal(plain.IsInitialized, scaled.IsInitialized);
            Check.Close(plain.Value, scaled.Value, because: $"close {close}");
        }
    }

    [Fact]
    public void Trades_and_quotes_contribute_their_price()
    {
        Trix fromTrades = new(1);
        fromTrades.Update(Make.Trade(price: 200m));
        fromTrades.Update(Make.Trade(price: 250m));
        Assert.Equal(25m, fromTrades.Value);

        // The default price type takes the mid of a quote.
        Trix fromQuotes = new(1);
        fromQuotes.Update(Make.Quote(bid: 99m, ask: 101m));
        fromQuotes.Update(Make.Quote(bid: 109m, ask: 111m));
        Assert.Equal(10m, fromQuotes.Value);
    }

    [Fact]
    public void Bars_contribute_their_close()
    {
        Trix trix = new(1);
        trix.Update(Make.Bar(high: 130m, low: 90m, close: 100m));
        trix.Update(Make.Bar(high: 150m, low: 100m, close: 120m));

        Assert.Equal(20m, trix.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(period));
    }

    [Fact]
    public void Reset_clears_all_three_stages()
    {
        Trix trix = new(2);
        foreach (decimal v in new[] { 900m, 100m, 500m, 700m })
        {
            trix.UpdateRaw(v);
        }

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        // If any stage had kept its state the replay of the hand-computed table would not reproduce it.
        trix.UpdateRaw(3m);
        trix.UpdateRaw(6m);
        Assert.False(trix.IsInitialized);
        trix.UpdateRaw(9m);
        Check.Close(320m / 7m, trix.Value);
    }
}
