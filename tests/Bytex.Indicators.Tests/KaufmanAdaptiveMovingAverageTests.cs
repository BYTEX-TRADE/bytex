using System.Globalization;
using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Kaufman's Adaptive Moving Average (Perry J. Kaufman, Smarter Trading):
//   ER = |x[t] - x[t-N]| / sum_{k=t-N+1}^{t} |x[k] - x[k-1]|   (0 when volatility is 0)
//   fastSC = 2 / (fast + 1),  slowSC = 2 / (slow + 1)
//   SC = (ER * (fastSC - slowSC) + slowSC)^2
//   KAMA[N-1] = x[N-1] (seed);  KAMA[t] = KAMA[t-1] + SC[t] * (x[t] - KAMA[t-1]) for t >= N.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period = 3, fast = 2 (fastSC = 2/3), slow = 30 (slowSC = 2/31).
        // Inputs: 10, 11, 12, 13, 11, 11, 14.
        //   t = 0..2: warm-up; seed = x[2] = 12.
        //   t = 3 (13): change = |13 - 10| = 3, vol = 1 + 1 + 1 = 3 -> ER = 1, SC = (2/3)^2 = 4/9
        //               KAMA = 12 + (4/9)*(13 - 12) = 112/9
        //   t = 4 (11): change = |11 - 11| = 0, vol = 1 + 1 + 2 = 4 -> ER = 0, SC = (2/31)^2 = 4/961
        //               KAMA = 112/9 + (4/961)*(11 - 112/9)
        //   t = 5 (11): change = |11 - 12| = 1, vol = 1 + 2 + 0 = 3 -> ER = 1/3, scaled = (1/3)*(2/3 - 2/31) + 2/31 = 74/279
        //   t = 6 (14): change = |14 - 13| = 1, vol = 2 + 0 + 3 = 5 -> ER = 1/5
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 2, slowPeriod: 30);

        foreach (decimal v in new[] { 10m, 11m, 12m })
        {
            kama.UpdateRaw(v);
            Assert.True(kama.HasInputs);
            Assert.False(kama.IsInitialized);
            Assert.Equal(0m, kama.Value);
        }

        decimal fastSc = 2m / 3m;
        decimal slowSc = 2m / 31m;

        kama.UpdateRaw(13m);
        decimal k3 = 12m + (4m / 9m) * (13m - 12m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(4m / 9m, kama.SmoothingConstant);
        Check.Close(k3, kama.Value);

        kama.UpdateRaw(11m);
        decimal sc4 = slowSc * slowSc;
        decimal k4 = k3 + sc4 * (11m - k3);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(sc4, kama.SmoothingConstant);
        Check.Close(k4, kama.Value);

        kama.UpdateRaw(11m);
        decimal scaled5 = (1m / 3m) * (fastSc - slowSc) + slowSc;
        decimal sc5 = scaled5 * scaled5;
        decimal k5 = k4 + sc5 * (11m - k4);
        Check.Close(1m / 3m, kama.EfficiencyRatio);
        Check.Close(sc5, kama.SmoothingConstant);
        Check.Close(k5, kama.Value);

        kama.UpdateRaw(14m);
        decimal scaled6 = 0.2m * (fastSc - slowSc) + slowSc;
        decimal sc6 = scaled6 * scaled6;
        decimal k6 = k5 + sc6 * (14m - k5);
        Check.Close(0.2m, kama.EfficiencyRatio);
        Check.Close(sc6, kama.SmoothingConstant);
        Check.Close(k6, kama.Value);
    }

    [Fact]
    public void Values_match_independent_50_digit_decimal_reference_on_stockcharts_closes()
    {
        // Computed independently in Python using decimal.Decimal at 50-digit precision
        // over Series.StockChartsCloses with default parameters (10, 2, 30).
        (int Index, decimal ExpectedKama, decimal ExpectedEr)[] reference =
        [
            (10, 46.061774325346545024m, 0.443398379550382289m),
            (11, 46.056928856315016892m, 0.571992226606206937m),
            (12, 46.017251199068944567m, 0.389908134735720943m),
            (13, 46.077782453749690166m, 0.686943543821728166m),
            (14, 46.116537235268436581m, 0.616311340986501829m),
            (15, 46.105989577682643210m, 0.398590499424002168m),
            (16, 46.100550660132892852m, 0.345573867197581388m),
            (17, 46.124886175829392286m, 0.357373013286991782m),
            (18, 46.127212082205161968m, 0.149603190271252024m),
            (19, 46.115373978138966199m, 0.152766653898387715m),
            (20, 46.116853878501072034m, 0.098169512382710352m),
            (21, 46.118385799302349571m, 0.069603580156790554m),
            (22, 46.115606404233348881m, 0.030486499709506773m),
            (23, 46.118642533470280525m, 0.050746983623244813m),
            (24, 46.112129223727992310m, 0.124373144382625184m),
        ];

        KaufmanAdaptiveMovingAverage kama = new();
        Dictionary<int, (decimal Kama, decimal Er)> byIndex = reference.ToDictionary(r => r.Index, r => (r.ExpectedKama, r.ExpectedEr));

        for (int i = 0; i < Series.StockChartsCloses.Length; i++)
        {
            kama.UpdateRaw(Series.StockChartsCloses[i]);
            if (byIndex.TryGetValue(i, out (decimal Kama, decimal Er) expected))
            {
                Assert.True(kama.IsInitialized, $"index {i}");
                Check.Close(expected.Kama, kama.Value, 0.00000000000000001m, $"KAMA at index {i}");
                Check.Close(expected.Er, kama.EfficiencyRatio, 0.00000000000000001m, $"ER at index {i}");
            }
            else
            {
                Assert.False(kama.IsInitialized, $"index {i}");
            }
        }
    }

    [Theory]
    [InlineData(1, 2, 30)]
    [InlineData(5, 2, 30)]
    [InlineData(10, 2, 30)]
    [InlineData(14, 3, 25)]
    public void From_the_first_textbook_value_on_it_matches_the_naive_reference(int period, int fastPeriod, int slowPeriod)
    {
        decimal[] closes = Series.Closes;
        (decimal Value, decimal EfficiencyRatio, decimal SmoothingConstant)?[] want = Reference.Kama(closes, period, fastPeriod, slowPeriod);
        KaufmanAdaptiveMovingAverage kama = new(period, fastPeriod, slowPeriod);
        int compared = 0;

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (want[i] is { } expected)
            {
                Assert.True(kama.IsInitialized, $"index {i}");
                Check.Close(expected.Value, kama.Value, because: $"KAMA index {i}");
                Check.Close(expected.EfficiencyRatio, kama.EfficiencyRatio, because: $"ER index {i}");
                Check.Close(expected.SmoothingConstant, kama.SmoothingConstant, because: $"SC index {i}");
                compared++;
            }
            else
            {
                Assert.False(kama.IsInitialized, $"initialized prematurely at index {i}");
            }
        }

        Assert.Equal(closes.Length - period, compared);
    }

    [Fact]
    public void Constant_prices_have_zero_efficiency_and_hold_price_without_drift()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 5);
        decimal price = 100m / 3m;

        for (int i = 0; i < 200; i++)
        {
            kama.UpdateRaw(price);
            if (i >= 5)
            {
                Assert.True(kama.IsInitialized);
                Assert.Equal(0m, kama.EfficiencyRatio);
                Assert.Equal(price, kama.Value);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Monotonic_trend_reaches_unit_efficiency_and_fast_smoothing(int sign)
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 5, fastPeriod: 2, slowPeriod: 30);
        decimal fastSc = (2m / 3m) * (2m / 3m);

        for (int i = 0; i < 15; i++)
        {
            kama.UpdateRaw(100m + sign * i * 2m);
            if (i >= 5)
            {
                Assert.Equal(1m, kama.EfficiencyRatio);
                Check.Close(fastSc, kama.SmoothingConstant);
            }
        }
    }

    [Fact]
    public void Sideways_chop_produces_zero_efficiency_and_slow_smoothing()
    {
        // Even-period oscillation (+2, -2, +2, -2) returns to its starting price with non-zero volatility.
        KaufmanAdaptiveMovingAverage kama = new(period: 4, fastPeriod: 2, slowPeriod: 30);
        decimal slowSc = (2m / 31m) * (2m / 31m);
        decimal[] chop = [100m, 102m, 100m, 102m, 100m, 102m, 100m, 102m];

        foreach (decimal v in chop)
        {
            kama.UpdateRaw(v);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(slowSc, kama.SmoothingConstant);
        Assert.True(Math.Abs(kama.Value - 102m) > 0m && Math.Abs(kama.Value - 102m) < 0.1m);
    }

    [Fact]
    public void Large_step_eviction_preserves_small_volatility_precision()
    {
        // After a huge jump leaves the rolling volatility window, small subsequent moves still yield exact ER = 1.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 30);

        kama.UpdateRaw(0m);
        kama.UpdateRaw(1e27m);
        kama.UpdateRaw(1e27m + 0.1m);
        kama.UpdateRaw(1e27m + 0.2m);
        kama.UpdateRaw(1e27m + 0.3m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
    }

    [Fact]
    public void Invalid_parameters_are_rejected_with_exact_parameter_names()
    {
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(0)).ParamName);
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(-5)).ParamName);
        Assert.Equal("fastPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(10, 0, 30)).ParamName);
        Assert.Equal("slowPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(10, 2, 0)).ParamName);
        Assert.Equal("fastPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(10, 30, 30)).ParamName);
        Assert.Equal("fastPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(10, 31, 30)).ParamName);
    }

    [Fact]
    public void Name_is_invariant_under_non_english_culture()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = comma;

            KaufmanAdaptiveMovingAverage kama = new(10, 2, 30);
            Assert.Equal("KAMA(10,2,30)", kama.Name);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData(PriceType.Bid, 99)]
    [InlineData(PriceType.Ask, 101)]
    [InlineData(PriceType.Mid, 100)]
    public void Quotes_respect_the_configured_price_type(PriceType priceType, decimal expected)
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 1, fastPeriod: 2, slowPeriod: 30, priceType: priceType);
        kama.Update(Make.Quote(bid: 99m, ask: 101m));
        kama.Update(Make.Quote(bid: 99m, ask: 101m));

        Assert.True(kama.IsInitialized);
        Assert.Equal(expected, kama.Value);
    }

    [Fact]
    public void Reset_clears_all_state_and_replays_identically()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 2, slowPeriod: 30);
        foreach (decimal v in new[] { 500m, 510m, 490m, 520m, 530m })
        {
            kama.UpdateRaw(v);
        }

        Assert.True(kama.IsInitialized);
        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0m, kama.SmoothingConstant);
        Assert.Equal(0, kama.Count);

        foreach (decimal v in new[] { 10m, 11m, 12m, 13m })
        {
            kama.UpdateRaw(v);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(112m / 9m, kama.Value);
    }
}
