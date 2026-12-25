using Xunit;

namespace Bytex.Community.KamaVolatilityRegime.Tests;

public class KaufmanAverageTests
{
    // Reference values computed independently in Python with 50-digit decimal arithmetic
    // for KAMA(5, 2, 30), using Kaufman's definition and a seed from the previous close.
    private static readonly decimal[] Prices =
    [
        100.00m, 101.50m, 103.25m, 102.80m, 105.10m,
        107.40m, 106.90m, 109.50m, 112.00m, 111.20m,
        114.60m, 114.60m, 114.60m, 113.10m, 115.80m,
        112.40m, 116.20m, 111.90m, 117.50m, 120.00m,
    ];

    private static readonly decimal[] Expected =
    [
        105.931794465535m, 106.183567996449m, 107.102150259742m, 108.910519707462m, 109.452875060265m,
        110.775481439054m, 111.988040499728m, 112.702130737834m, 112.715125124877m, 113.282804173085m,
        113.232452236297m, 113.298359956895m, 113.258859429520m, 113.425679356693m, 113.671959838649m,
    ];

    private static readonly decimal[] ExpectedEr =
    [
        0.891566265060m, 0.739726027397m, 0.766871165644m, 0.901960784314m, 0.701149425287m,
        0.734693877551m, 0.827956989247m, 0.761194029851m, 0.192982456140m, 0.605263157895m,
        0.289473684211m, 0.140350877193m, 0.171974522293m, 0.222222222222m, 0.214285714286m,
    ];

    [Fact]
    public void It_matches_an_independent_reference_series()
    {
        KaufmanAverage kama = new(5, 2, 30);
        for (int i = 0; i < Prices.Length; i++)
        {
            kama.Update(Prices[i]);
            if (i < 5)
            {
                Assert.False(kama.IsInitialized, $"index {i}");
                continue;
            }

            Assert.True(kama.IsInitialized, $"index {i}");
            Assert.True(Math.Abs(Expected[i - 5] - kama.Value) < 1e-9m, $"value index {i}: {kama.Value}");
            Assert.True(Math.Abs(ExpectedEr[i - 5] - kama.EfficiencyRatio) < 1e-9m, $"ER index {i}: {kama.EfficiencyRatio}");
        }
    }

    [Fact]
    public void A_straight_line_has_efficiency_one_and_is_tracked_closely()
    {
        KaufmanAverage kama = new(10);
        for (int i = 1; i <= 60; i++)
        {
            kama.Update(100m + i);
        }

        Assert.Equal(1m, kama.EfficiencyRatio);
        Assert.True(Math.Abs(160m - kama.Value) < 3m, $"value {kama.Value}");
    }

    [Fact]
    public void A_flat_series_has_efficiency_zero_and_does_not_divide_by_zero()
    {
        KaufmanAverage kama = new(10);
        for (int i = 0; i < 40; i++)
        {
            kama.Update(250m);
        }

        Assert.True(kama.IsInitialized);
        Assert.Equal(0m, kama.EfficiencyRatio);
        Assert.Equal(250m, kama.Value);
    }

    [Fact]
    public void Invalid_periods_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAverage(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAverage(10, 0, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAverage(10, 30, 30));
    }
}

public class WilderAtrTests
{
    [Fact]
    public void It_seeds_with_the_simple_average_and_then_smooths_like_wilder()
    {
        // Bars: (high, low, close). True ranges: 2, 3, 4, then 5.
        WilderAtr atr = new(3);
        atr.Update(11m, 9m, 10m);
        atr.Update(12m, 9m, 11m);
        Assert.False(atr.IsInitialized);
        atr.Update(15m, 11m, 12m);
        Assert.True(atr.IsInitialized);
        Assert.Equal(3m, atr.Value); // (2 + 3 + 4) / 3

        atr.Update(17m, 12m, 16m); // TR = max(5, |17-12|, |12-12|) = 5
        Assert.Equal((3m * 2m + 5m) / 3m, atr.Value);
    }
}
