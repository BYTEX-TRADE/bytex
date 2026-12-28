using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// KAMA (Kaufman, 1995): speed up when the efficiency ratio is high and slow down
// when it is low. The first window is the mean seed; the first adaptive value is
// published on the next observation.
public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Official_fixture_a_uses_the_first_window_mean_as_seed()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        Assert.True(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);

        kama.UpdateRaw(10m);
        Assert.True(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);

        kama.UpdateRaw(14m);
        Assert.True(kama.IsInitialized);
        Check.Close(10m + 16m / 9m, kama.Value);
    }

    [Fact]
    public void Official_fixture_b_returns_10_75_for_zero_efficiency()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        kama.UpdateRaw(10m);
        kama.UpdateRaw(12m);
        Assert.False(kama.IsInitialized);

        kama.UpdateRaw(10m);
        Assert.True(kama.IsInitialized);
        Check.Close(10.75m, kama.Value);
    }

    [Theory]
    [InlineData(2, 2, 30)]
    [InlineData(5, 2, 30)]
    [InlineData(10, 2, 30)]
    public void Values_match_the_independent_reference_on_a_long_series(int period, int fastPeriod, int slowPeriod)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.Kama(closes, period, fastPeriod, slowPeriod);
        KaufmanAdaptiveMovingAverage kama = new(period, fastPeriod, slowPeriod);

        for (int i = 0; i < closes.Length; i++)
        {
            kama.UpdateRaw(closes[i]);

            Assert.Equal(i >= period, kama.IsInitialized);
            if (i < period)
            {
                Assert.Equal(0m, kama.Value);
            }
            else
            {
                Check.Close(want[i]!.Value, kama.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void Flat_prices_hold_without_drift()
    {
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        for (int i = 0; i < 5; i++)
        {
            kama.UpdateRaw(10m);
            Assert.Equal(i >= 2, kama.IsInitialized);
            Assert.Equal(i >= 2 ? 10m : 0m, kama.Value);
        }
    }

    [Fact]
    public void Reset_replays_the_same_flags_and_values()
    {
        decimal[] inputs = [10m, 12m, 8m, 9m, 13m, 11m, 7m, 12m, 10m, 15m];
        KaufmanAdaptiveMovingAverage kama = new(period: 2, fastPeriod: 2, slowPeriod: 3);

        List<(bool Initialized, decimal Value)> first = Run(kama, inputs);
        kama.Reset();

        Assert.False(kama.HasInputs);
        Assert.False(kama.IsInitialized);
        Assert.Equal(0m, kama.Value);

        List<(bool Initialized, decimal Value)> second = Run(kama, inputs);
        Assert.Equal(first.Count, second.Count);
        for (int i = 0; i < first.Count; i++)
        {
            Assert.Equal(first[i], second[i]);
        }
    }

    [Theory]
    [InlineData(0, 2, 3)]
    [InlineData(-1, 2, 3)]
    [InlineData(2, 0, 3)]
    [InlineData(2, 2, 0)]
    [InlineData(2, 3, 3)]
    [InlineData(2, 4, 3)]
    public void Invalid_periods_are_rejected(int period, int fastPeriod, int slowPeriod)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(period, fastPeriod, slowPeriod));
    }

    private static List<(bool Initialized, decimal Value)> Run(
        KaufmanAdaptiveMovingAverage kama,
        IReadOnlyList<decimal> inputs)
    {
        List<(bool Initialized, decimal Value)> result = [];
        foreach (decimal input in inputs)
        {
            kama.UpdateRaw(input);
            result.Add((kama.IsInitialized, kama.Value));
        }

        return result;
    }
}
