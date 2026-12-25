using System.Globalization;
using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA formula (Perry Kaufman):
//   ER = |close - close[period ago]| / sum(|close[i] - close[i - 1]| over period steps), 0 when path is flat
//   SC = (ER * (2/(fast+1) - 2/(slow+1)) + 2/(slow+1))^2
//   Seed = mean of first `period` inputs; IsInitialized flips at input `period + 1`.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Straight_move_gives_efficiency_one_and_matches_hand_derived_value()
    {
        // period=2, fast=2 (alpha=2/3), slow=3 (alpha=0.5); seed(10, 10) = 10
        // step 3 (14): |14-10| / (|10-10|+|14-10|) = 1; SC = 2/3, SC^2 = 4/9 -> 10 + 4/9 * 4 = 10 + 16/9
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);
        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);
        kama.UpdateRaw(14m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(3, kama.Count);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void Reversing_move_gives_efficiency_zero_and_matches_hand_derived_value()
    {
        // period=2, fast=2, slow=3; seed(10, 12) = 11
        // step 3 (10): |10-10| / (|12-10|+|10-12|) = 0; SC = 0.5, SC^2 = 0.25 -> 11 + 0.25 * (10 - 11) = 10.75
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        Assert.False(kama.IsInitialized);
        kama.UpdateRaw(10m);

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void Zero_length_price_path_has_zero_efficiency_and_stays_at_price()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 2, slowPeriod: 30);

        for (int i = 0; i < 6; i++)
        {
            kama.UpdateRaw(25m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(25m, kama.Value);
    }

    [Theory]
    [InlineData(5, 2, 20)]
    [InlineData(10, 2, 30)]
    [InlineData(14, 3, 25)]
    public void Values_match_the_naive_reference_on_a_long_series(int period, int fastPeriod, int slowPeriod)
    {
        decimal[] closes = Series.Closes;
        (decimal?[] wantValues, decimal?[] wantEr) = Reference.Kama(closes, period, fastPeriod, slowPeriod);
        KaufmanAdaptiveMovingAverage kama = new(period, fastPeriod, slowPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);
            if (wantValues[i] is { } expected)
            {
                Assert.True(kama.IsInitialized, $"index {i}");
                Check.Close(wantEr[i]!.Value, kama.EfficiencyRatio, because: $"ER index {i}");
                Check.Close(expected, kama.Value, because: $"value index {i}");
            }
            else
            {
                Assert.False(kama.IsInitialized, $"index {i}");
            }
        }
    }

    [Fact]
    public void It_becomes_initialized_on_the_period_plus_first_input()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 4, fastPeriod: 2, slowPeriod: 10);

        for (int i = 1; i <= 4; i++)
        {
            kama.UpdateRaw(i * 10m);
            Assert.True(kama.HasInputs);
            Assert.False(kama.IsInitialized, $"after {i} inputs");
        }

        kama.UpdateRaw(50m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(5, kama.Count);
    }

    [Theory]
    [InlineData(0, 2, 30)]
    [InlineData(10, 0, 30)]
    [InlineData(10, 2, 0)]
    [InlineData(-1, 2, 30)]
    public void Non_positive_periods_are_rejected(int period, int fastPeriod, int slowPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period, fastPeriod, slowPeriod));
    }

    [Fact]
    public void Quotes_contribute_the_configured_side()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3, priceType: PriceType.Ask);

        kama.Update(Make.Quote(bid: 10m, ask: 10m));
        kama.Update(Make.Quote(bid: 10m, ask: 12m));
        kama.Update(Make.Quote(bid: 10m, ask: 10m));

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(10.75m, kama.Value);
    }

    [Fact]
    public void Reset_clears_state_and_replays_from_scratch()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        kama.UpdateRaw(100m);
        kama.UpdateRaw(200m);
        kama.UpdateRaw(300m);

        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0, kama.Count);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(10m);
        kama.UpdateRaw(14m);
        Assert.True(kama.IsInitialized);
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void Period_one_initializes_on_second_input_and_tracks_move()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 1, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        Assert.False(kama.IsInitialized);
        Assert.Equal(1, kama.Count);

        kama.UpdateRaw(14m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(2, kama.Count);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void Equal_fast_and_slow_periods_use_constant_smoothing_regardless_of_efficiency()
    {
        KaufmanAdaptiveMovingAverage straight = new(period: 2, fastPeriod: 3, slowPeriod: 3);
        straight.UpdateRaw(10m);
        straight.UpdateRaw(10m);
        straight.UpdateRaw(14m);

        Assert.Equal(1m, straight.EfficiencyRatio);
        Assert.Equal(11m, straight.Value);

        KaufmanAdaptiveMovingAverage reversing = new(period: 2, fastPeriod: 3, slowPeriod: 3);
        reversing.UpdateRaw(10m);
        reversing.UpdateRaw(12m);
        reversing.UpdateRaw(10m);

        Assert.Equal(0m, reversing.EfficiencyRatio);
        Assert.Equal(10.75m, reversing.Value);
    }

    [Fact]
    public void Bar_and_trade_inputs_match_raw_updates()
    {
        decimal[] closes = [10m, 10m, 14m, 16m];
        KaufmanAdaptiveMovingAverage raw = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        KaufmanAdaptiveMovingAverage fromBars = new(period: 2, fastPeriod: 2, slowPeriod: 3);
        KaufmanAdaptiveMovingAverage fromTrades = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        foreach (decimal price in closes)
        {
            raw.UpdateRaw(price);
            fromBars.Update(Make.Bar(high: price + 5m, low: price - 5m, close: price));
            fromTrades.Update(Make.Trade(price));

            Assert.Equal(raw.IsInitialized, fromBars.IsInitialized);
            Assert.Equal(raw.IsInitialized, fromTrades.IsInitialized);
            Assert.Equal(raw.EfficiencyRatio, fromBars.EfficiencyRatio);
            Assert.Equal(raw.EfficiencyRatio, fromTrades.EfficiencyRatio);
            Assert.Equal(raw.Value, fromBars.Value);
            Assert.Equal(raw.Value, fromTrades.Value);
        }
    }

    [Fact]
    public void Name_and_factory_are_invariant_under_comma_decimal_culture()
    {
        CultureInfo previousCulture = CultureInfo.CurrentCulture;
        CultureInfo previousUiCulture = CultureInfo.CurrentUICulture;
        CultureInfo comma = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        comma.NumberFormat.NumberDecimalSeparator = ",";
        comma.NumberFormat.NumberGroupSeparator = ".";

        try
        {
            CultureInfo.CurrentCulture = comma;
            CultureInfo.CurrentUICulture = comma;
            Assert.Equal("0,5", 0.5m.ToString());

            KaufmanAdaptiveMovingAverage direct = new(period: 10, fastPeriod: 2, slowPeriod: 30);
            Assert.Equal("KAMA(10,2,30)", direct.Name);

            BuiltinIndicatorFactory factory = new();
            KaufmanAdaptiveMovingAverage created = Assert.IsType<KaufmanAdaptiveMovingAverage>(
                factory.Create("KAMA", new Dictionary<string, string>
                {
                    ["period"] = "6",
                    ["fast"] = "3",
                    ["slow"] = "12",
                }));
            Assert.Equal("KAMA(6,3,12)", created.Name);

            for (int i = 0; i < 8; i++)
            {
                created.UpdateRaw(100m + i * 2m);
            }

            Assert.True(created.IsInitialized);
            Assert.Equal(1m, created.EfficiencyRatio);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            CultureInfo.CurrentUICulture = previousUiCulture;
        }
    }
}
