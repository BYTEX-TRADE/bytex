using System.Globalization;
using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA (Perry Kaufman):
//   ER = |p[t] - p[t - N]| / sum_{i=1..N} |p[t - i + 1] - p[t - i]|  (0 when the path length is 0)
//   SC = (ER * (2 / (fast + 1) - 2 / (slow + 1)) + 2 / (slow + 1))^2
//   KAMA[N - 1] = mean(p[0..N - 1])  (seed on input N)
//   KAMA[t] = KAMA[t - 1] + SC * (p[t] - KAMA[t - 1])  (initialized from input N + 1 onward)
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Straight_trend_produces_unit_efficiency_and_fast_smoothing()
    {
        // period = 2, fast = 2 (fastSC = 2/3), slow = 3 (slowSC = 1/2).
        // Seed on input 2: mean(10, 10) = 10.
        // Input 3 (14): change = |14 - 10| = 4, volatility = |10 - 10| + |14 - 10| = 4 => ER = 1.
        // SC = (2/3)^2 = 4/9 => KAMA = 10 + (4/9) * (14 - 10) = 10 + 16/9.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        Assert.True(kama.HasInputs);
        Assert.False(kama.IsInitialized);

        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);
        Assert.Equal(10m, kama.Value);

        kama.UpdateRaw(14m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(3, kama.Count);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void Round_trip_produces_zero_efficiency_and_slow_smoothing()
    {
        // period = 2, fast = 2 (fastSC = 2/3), slow = 3 (slowSC = 1/2).
        // Seed on input 2: mean(10, 12) = 11.
        // Input 3 (10): change = |10 - 10| = 0, volatility = |12 - 10| + |10 - 12| = 4 => ER = 0.
        // SC = (1/2)^2 = 1/4 = 0.25 => KAMA = 11 + 0.25 * (10 - 11) = 10.75.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        Assert.False(kama.IsInitialized);
        Assert.Equal(11m, kama.Value);

        kama.UpdateRaw(10m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void Zero_length_price_path_reports_zero_efficiency_and_holds_level()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 2, slowPeriod: 30);
        decimal seed = 4m / 3m;

        for (int i = 0; i < 40; i++)
        {
            kama.UpdateRaw(seed);
            if (i >= 3)
            {
                Assert.True(kama.IsInitialized);
                Assert.Equal(0m, kama.EfficiencyRatio);
                Assert.Equal(seed, kama.Value);
            }
        }
    }

    [Fact]
    public void Zero_length_path_after_prior_movement_falls_back_to_slow_smoothing()
    {
        // period = 2, fast = 2, slow = 3 (slowSC^2 = 0.25).
        // Inputs: 10, 14 (seed = 12), 14 (change=4, vol=4, ER=1, SC=4/9 => 12 + 8/9),
        //         14 (change=0, vol=0 => ER=0, SC=0.25 => (12 + 8/9) + 0.25 * (14 - 12 - 8/9) = 12 + 8/9 + 5/18 = 13 + 1/6).
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(14m);
        kama.UpdateRaw(14m);
        Check.Close(12m + 8m / 9m, kama.Value);
        Assert.Equal(1m, kama.EfficiencyRatio);

        kama.UpdateRaw(14m);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(13m + 1m / 6m, kama.Value);
    }

    [Theory]
    [InlineData(1, 2, 30)]
    [InlineData(2, 2, 3)]
    [InlineData(5, 2, 15)]
    [InlineData(10, 2, 30)]
    public void Values_and_efficiency_match_the_naive_reference_on_a_long_series(int period, int fastPeriod, int slowPeriod)
    {
        decimal[] closes = Series.Closes;
        (decimal?[] wantValues, decimal?[] wantEr) = Reference.Kama(closes, period, fastPeriod, slowPeriod);
        KaufmanAdaptiveMovingAverage kama = new(period, fastPeriod, slowPeriod);
        int compared = 0;

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (wantValues[i] is { } expectedValue)
            {
                Assert.True(kama.IsInitialized, $"expected initialized at index {i}");
                Check.Close(expectedValue, kama.Value, because: $"value at index {i}");
                Check.Close(wantEr[i]!.Value, kama.EfficiencyRatio, because: $"efficiency at index {i}");
                compared++;
            }
            else
            {
                Assert.False(kama.IsInitialized, $"initialized too early at index {i}");
            }
        }

        Assert.Equal(closes.Length - period, compared);
    }

    [Fact]
    public void Efficiency_stays_bounded_when_volatility_exceeds_decimal_max_value()
    {
        // Steps are 5e28 each so rolling volatility = 1e29 > decimal.MaxValue, while net change = 0 => ER = 0.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(0m);
        kama.UpdateRaw(5e28m);
        Assert.Equal(2.5e28m, kama.Value);

        kama.UpdateRaw(0m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(1.875e28m, kama.Value); // 2.5e28 + 0.25 * (0 - 2.5e28)
    }

    [Fact]
    public void Eviction_of_a_large_move_preserves_small_path_precision()
    {
        // A 1e28 spike followed by tiny 0.1 moves must not leave rounding residual once the spike leaves the window.
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(0m);
        kama.UpdateRaw(1e28m);
        kama.UpdateRaw(0m);
        kama.UpdateRaw(0.1m);
        kama.UpdateRaw(0.2m);

        Assert.Equal(1m, kama.EfficiencyRatio);
    }

    [Fact]
    public void Largest_fast_and_slow_periods_keep_positive_smoothing_constants()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: int.MaxValue - 1, slowPeriod: int.MaxValue);

        kama.UpdateRaw(0m);
        kama.UpdateRaw(0m);
        kama.UpdateRaw(1e18m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.True(kama.Value > 0m);
    }

    [Fact]
    public void Quotes_contribute_the_configured_side()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3, priceType: PriceType.Ask);

        kama.Update(Make.Quote(bid: 1m, ask: 10m));
        kama.Update(Make.Quote(bid: 1m, ask: 12m));
        kama.Update(Make.Quote(bid: 1m, ask: 10m));

        Assert.True(kama.IsInitialized);
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void Invalid_periods_name_the_offending_parameter()
    {
        Assert.Equal("period", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period: 0)).ParamName);
        Assert.Equal("fastPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(10, fastPeriod: 0)).ParamName);
        Assert.Equal("slowPeriod", Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(10, 2, slowPeriod: -5)).ParamName);
    }

    [Fact]
    public void Name_uses_invariant_culture_under_comma_decimal_locale()
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            comma.NumberFormat.NumberDecimalSeparator = ",";
            CultureInfo.CurrentCulture = comma;

            Assert.Equal("KAMA(10,2,30)", new KaufmanAdaptiveMovingAverage().Name);
            Assert.Equal("KAMA(2,2,3)", new KaufmanAdaptiveMovingAverage(2, 2, 3).Name);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void Factory_rejects_malformed_parameters()
    {
        BuiltinIndicatorFactory factory = new();

        Assert.Throws<ArgumentException>(() => factory.Create("KAMA", new Dictionary<string, string> { ["fast"] = "abc" }));
        Assert.Throws<ArgumentException>(() => factory.Create("KAMA", new Dictionary<string, string> { ["slow"] = "3.5" }));
        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("KAMA", new Dictionary<string, string> { ["slow"] = "0" }));
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_cleanly()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(100m);
        kama.UpdateRaw(150m);
        kama.UpdateRaw(200m);
        Assert.True(kama.IsInitialized);

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0, kama.Count);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        kama.UpdateRaw(10m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10.75m, kama.Value);
    }
}
