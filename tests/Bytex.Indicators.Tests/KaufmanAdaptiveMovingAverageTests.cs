using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Kaufman's adaptive moving average over a window of N + 1 closes:
// ER = |close now - close N bars ago| / the sum of the N absolute bar-to-bar changes,
// SC = (ER * (fast constant - slow constant) + slow constant) squared, where a constant is 2 / (period + 1),
// KAMA = the previous KAMA + SC * (close - the previous KAMA), and the first KAMA is the close itself.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // period 2, fast 3 (constant 0.5), slow 7 (constant 0.25), so SC = (0.25 * ER + 0.25)^2
        // close  window        net  travel  ER    SC        KAMA
        // 10
        // 12
        // 10     10, 12, 10    0    2 + 2   0     0.0625    10          (the first value is the close)
        // 12     12, 10, 12    0    2 + 2   0     0.0625    10.125      (10 + 0.0625 * 2)
        // 14     10, 12, 14    4    2 + 2   1     0.25      11.09375    (10.125 + 0.25 * 3.875)
        // 11     12, 14, 11    1    2 + 3   0.2   0.09      11.0853125  (11.09375 + 0.09 * -0.09375)
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 3, slowPeriod: 7);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        Assert.False(kama.IsInitialized);
        Assert.True(kama.HasInputs);

        kama.UpdateRaw(10m);
        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(10m, kama.Value, because: "the first value is the close itself");

        kama.UpdateRaw(12m);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(10.125m, kama.Value, because: "10 + 0.0625 * 2");

        kama.UpdateRaw(14m);
        Assert.Equal(1m, kama.EfficiencyRatio);
        Check.Close(11.09375m, kama.Value, because: "10.125 + 0.25 * 3.875");

        kama.UpdateRaw(11m);
        Check.Close(0.2m, kama.EfficiencyRatio, because: "net 1 over travel 5");
        Check.Close(11.0853125m, kama.Value, because: "11.09375 + 0.09 * -0.09375");
    }

    [Theory]
    [InlineData(1, 2, 30)]
    [InlineData(5, 2, 30)]
    [InlineData(25, 2, 30)]
    [InlineData(10, 5, 12)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period, int fast, int slow)
    {
        decimal?[] expected = Reference.Kama(Series.Closes, period, fast, slow);
        KaufmanAdaptiveMovingAverage kama = new(period, fast, slow);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            kama.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(expected[i].HasValue, kama.IsInitialized);
            if (expected[i] is { } value)
            {
                Check.Close(value, kama.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void A_price_that_never_moves_has_no_trend_to_follow()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 3, fastPeriod: 2, slowPeriod: 30);
        for (int i = 0; i < 6; i++)
        {
            kama.UpdateRaw(100m);
        }

        Assert.Equal(0m, kama.EfficiencyRatio);
        Check.Close(100m, kama.Value, because: "a flat window leaves the average where it started");
    }

    [Fact]
    public void Reset_returns_it_to_its_uninitialized_state()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 3, slowPeriod: 7);
        foreach (decimal close in new[] { 10m, 12m, 10m, 12m })
        {
            kama.UpdateRaw(close);
        }

        Assert.True(kama.IsInitialized);
        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(0, kama.Count);

        kama.UpdateRaw(5m);
        kama.UpdateRaw(6m);
        kama.UpdateRaw(7m);
        Check.Close(7m, kama.Value, because: "it seeds again from the first complete window");
    }

    [Fact]
    public void The_factory_creates_it_with_its_parameters_in_the_name()
    {
        IIndicator created = new BuiltinIndicatorFactory().Create("KAMA", new Dictionary<string, string>
        {
            ["period"] = "10",
            ["fast"] = "3",
            ["slow"] = "40",
        });

        KaufmanAdaptiveMovingAverage kama = Assert.IsType<KaufmanAdaptiveMovingAverage>(created);
        Assert.Equal("KAMA(10,3,40)", kama.Name);
        Assert.Equal((10, 3, 40), (kama.Period, kama.FastPeriod, kama.SlowPeriod));
    }

    [Fact]
    public void It_refuses_a_slow_period_shorter_than_the_fast_one()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period: 10, fastPeriod: 30, slowPeriod: 2));
    }
}
