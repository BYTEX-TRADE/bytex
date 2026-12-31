using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 2, fast SC = 1/2, slow SC = 1/4; ER = 1/2 gives squared SC = 9/64.
        KaufmanAdaptiveMovingAverage kama = new(2, 3, 7);
        decimal[] inputs = [0m, 2m, 4m, 2m, 8m, 8m, 8m];
        decimal[] ratios = [0m, 0m, 1m, 0m, 0.5m, 1m, 0m];
        decimal[] constants = [0m, 0m, 0.25m, 0.0625m, 0.140625m, 0.25m, 0.0625m];
        decimal[] values = [0m, 2m, 2.5m, 2.46875m, 3.24658203125m, 4.4349365234375m, 4.65775299072265625m];

        for (int i = 0; i < inputs.Length; i++)
        {
            kama.UpdateRaw(inputs[i]);
            Assert.Equal(values[i], kama.Value);
            Assert.Equal(ratios[i], kama.EfficiencyRatio);
            Assert.Equal(constants[i], kama.SmoothingConstant);
        }
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(1, 2, 30)]
    [InlineData(2, 3, 7)]
    [InlineData(10, 2, 30)]
    [InlineData(20, 4, 4)]
    public void Values_match_the_naive_reference_on_a_long_series(int period, int fastPeriod, int slowPeriod)
    {
        decimal[] inputs = Enumerable.Range(0, 2000).Select(i => 100m + i / 10m + (i * 17 % 31) / 7m).ToArray();
        decimal[] want = Reference.Kama(inputs, period, fastPeriod, slowPeriod);
        KaufmanAdaptiveMovingAverage kama = new(period, fastPeriod, slowPeriod);

        for (int i = 0; i < inputs.Length; i++)
        {
            kama.UpdateRaw(inputs[i]);
            Check.Close(want[i], kama.Value, because: $"index {i}");
            Assert.InRange(kama.EfficiencyRatio, 0m, 1m);
        }
    }

    [Fact]
    public void A_constant_series_stays_exact_with_zero_efficiency()
    {
        foreach (decimal price in new[] { 0m, 0.1m, 100m, decimal.MaxValue, decimal.MinValue })
        {
            KaufmanAdaptiveMovingAverage kama = new(10, 3, 7);
            for (int i = 0; i < 100; i++)
            {
                kama.UpdateRaw(price);
                Assert.Equal(price, kama.Value);
                Assert.Equal(0m, kama.EfficiencyRatio);
                Assert.Equal(i < 10 ? 0m : 0.0625m, kama.SmoothingConstant);
            }
        }
    }

    [Fact]
    public void A_trend_uses_fast_smoothing_and_oscillation_uses_slow_smoothing()
    {
        KaufmanAdaptiveMovingAverage trend = new(10, 3, 7);
        KaufmanAdaptiveMovingAverage chop = new(10, 3, 7);
        for (int i = 0; i < 100; i++)
        {
            decimal priorTrend = trend.Value;
            decimal priorChop = chop.Value;
            decimal oscillation = i % 2 == 0 ? 0m : 10m;
            trend.UpdateRaw(i);
            chop.UpdateRaw(oscillation);
            if (i >= 10)
            {
                Assert.Equal(1m, trend.EfficiencyRatio);
                Assert.Equal(0m, chop.EfficiencyRatio);
                Assert.Equal(0.25m, trend.SmoothingConstant);
                Assert.Equal(0.0625m, chop.SmoothingConstant);
                Check.Close(priorTrend + 0.25m * (i - priorTrend), trend.Value);
                Check.Close(priorChop + 0.0625m * (oscillation - priorChop), chop.Value);
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(10)]
    public void Initialization_requires_period_changes_and_reset_replays_every_state(int period)
    {
        KaufmanAdaptiveMovingAverage kama = new(period);
        decimal[] inputs = Series.Closes;
        List<(decimal Value, decimal Ratio, decimal Constant)> states = [];
        for (int replay = 0; replay < 2; replay++)
        {
            Assert.False(kama.HasInputs);
            Assert.False(kama.IsInitialized);
            Assert.Equal(0, kama.Count);
            Assert.Equal(0m, kama.Value);
            Assert.Equal(0m, kama.EfficiencyRatio);
            Assert.Equal(0m, kama.SmoothingConstant);
            for (int i = 0; i < inputs.Length; i++)
            {
                kama.UpdateRaw(inputs[i]);
                Assert.True(kama.HasInputs);
                Assert.Equal(i >= period, kama.IsInitialized);
                Assert.Equal(i + 1, kama.Count);
                if (i < period)
                {
                    Assert.Equal(inputs[i], kama.Value);
                }

                (decimal Value, decimal Ratio, decimal Constant) state = (kama.Value, kama.EfficiencyRatio, kama.SmoothingConstant);
                if (replay == 0)
                {
                    states.Add(state);
                }
                else
                {
                    Assert.Equal(states[i], state);
                }
            }

            kama.Reset();
        }
    }

    [Fact]
    public void Reset_during_seeding_discards_the_partial_window()
    {
        KaufmanAdaptiveMovingAverage kama = new(3, 3, 7);
        kama.UpdateRaw(900m);
        kama.UpdateRaw(100m);
        kama.Reset();

        for (int i = 1; i <= 3; i++)
        {
            kama.UpdateRaw(i);
            Assert.False(kama.IsInitialized);
            Assert.Equal((decimal)i, kama.Value);
            Assert.Equal(0m, kama.EfficiencyRatio);
            Assert.Equal(0m, kama.SmoothingConstant);
        }

        kama.UpdateRaw(4m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(3.25m, kama.Value);
    }

    [Theory]
    [InlineData(0, 2, 30, "period")]
    [InlineData(-1, 2, 30, "period")]
    [InlineData(10, 0, 30, "fastPeriod")]
    [InlineData(10, -1, 30, "fastPeriod")]
    [InlineData(10, 2, 0, "slowPeriod")]
    [InlineData(10, 2, -1, "slowPeriod")]
    [InlineData(10, 31, 30, "fastPeriod")]
    public void Invalid_periods_are_rejected_by_name(int period, int fastPeriod, int slowPeriod, string parameter)
    {
        Assert.Equal(parameter, Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period, fastPeriod, slowPeriod)).ParamName);
    }

    [Theory]
    [InlineData(PriceType.Bid, 99)]
    [InlineData(PriceType.Ask, 101)]
    [InlineData(PriceType.Mid, 100)]
    [InlineData(PriceType.Last, 100)]
    public void Quotes_use_the_selected_price(PriceType priceType, int firstPrice)
    {
        KaufmanAdaptiveMovingAverage kama = new(1, 3, 7, priceType);
        kama.Update(Make.Quote(bid: 99m, ask: 101m));
        kama.Update(Make.Quote(bid: 103m, ask: 105m));

        Assert.True(kama.IsInitialized);
        Assert.Equal(firstPrice + 1m, kama.Value);
    }

    [Fact]
    public void Large_prices_and_volatility_do_not_require_a_representable_sum()
    {
        foreach (decimal sign in new[] { -1m, 1m })
        {
            KaufmanAdaptiveMovingAverage kama = new(2, 3, 7);
            kama.UpdateRaw(sign * 4e28m);
            kama.UpdateRaw(sign * 5e28m);
            kama.UpdateRaw(sign * 6e28m);
            Assert.Equal(sign * 5.25e28m, kama.Value);
            Assert.Equal(1m, kama.EfficiencyRatio);
        }

        KaufmanAdaptiveMovingAverage oscillating = new(3, 3, 7);
        foreach (decimal value in new[] { 0m, 6e28m, 0m, 6e28m })
        {
            oscillating.UpdateRaw(value);
        }

        Assert.Equal(1m / 3m, oscillating.EfficiencyRatio);
        Assert.InRange(oscillating.Value, 0m, 6e28m);
    }

    [Fact]
    public void Evicting_large_changes_leaves_no_volatility_residue()
    {
        KaufmanAdaptiveMovingAverage kama = new(2, 1, 7);
        foreach (decimal value in new[] { 1e28m, 0.1m, 0.2m, 0.3m })
        {
            kama.UpdateRaw(value);
        }

        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.Equal(1m, kama.SmoothingConstant);
        Assert.Equal(0.3m, kama.Value);
        kama.UpdateRaw(0.3m);
        kama.UpdateRaw(0.3m);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0.3m, kama.Value);
    }

    [Fact]
    public void Large_smoothing_periods_and_invariant_names_are_supported()
    {
        using CommaDecimalCulture culture = new();
        KaufmanAdaptiveMovingAverage kama = new(1, int.MaxValue, int.MaxValue);
        Assert.Equal("KAMA(1,2147483647,2147483647)", kama.Name);
        kama.UpdateRaw(0m);
        kama.UpdateRaw(1m);
        decimal sc = 2m / (int.MaxValue + 1m);
        Assert.Equal(sc * sc, kama.SmoothingConstant);
        Assert.True(kama.Value > 0m);
    }
}
