using Bytex.Core.Model;

namespace Bytex.Indicators.Tests;

public class KaufmanAdaptiveMovingAverageTests
{
    [Fact]
    public void Seed_trend_reversal_flat_path_and_reset()
    {
        KaufmanAdaptiveMovingAverage k = new(2, 2, 3);
        k.UpdateRaw(10m);
        Assert.True(k.HasInputs);
        Assert.False(k.IsInitialized);
        k.UpdateRaw(10m);
        Assert.True(k.IsInitialized);
        Assert.Equal(10m, k.Value);
        k.UpdateRaw(14m);
        Assert.Equal(10m + 16m / 9m, k.Value, 20);
        k.Reset();
        Assert.False(k.HasInputs);
        Assert.False(k.IsInitialized);
        Assert.Equal(0m, k.Value);
        k.UpdateRaw(10m);
        k.UpdateRaw(12m);
        Assert.Equal(11m, k.Value);
        k.UpdateRaw(10m);
        Assert.Equal(10.75m, k.Value);
        k.UpdateRaw(10m);
        k.UpdateRaw(10m);
        // One fully directional move then a zero path while KAMA still lags.
        Assert.Equal(10.3125m, k.Value, 20);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(17)]
    public void Compare_with_rescanned_path_and_rational_gain(int n)
    {
        KaufmanAdaptiveMovingAverage k = new(n, 2, 5);
        decimal[] p = Enumerable.Range(0, 600).Select(i => i % 80 < 24 ? 7m : (i * i % 97) / 100m).ToArray();
        decimal expected = p.Take(n).Average();
        for (int i = 0; i < p.Length; i++)
        {
            k.UpdateRaw(p[i]);
            if (i < n) { continue; }
            decimal distance = 0m;
            for (int j = i - n; j < i; j++) { distance += Math.Abs(p[j + 1] - p[j]); }
            // Fast 2/3, slow 1/3: gain = (distance + displacement)^2 / (9 distance^2).
            decimal sum = distance + Math.Abs(p[i] - p[i - n]);
            decimal gain = distance == 0m ? 1m / 9m : sum * sum / (9m * distance * distance);
            expected = (1m - gain) * expected + gain * p[i];
            Assert.Equal(expected, k.Value, 18);
        }
    }

    [Fact]
    public void Default_period_matches_exact_fraction_reference_after_wrap_and_replay()
    {
        decimal[] prices = [101, 99, 102, 98, 98, 103, 100, 100, 104, 105,
                            101, 99, 96, 92, 101, 105, 100, 100, 104, 105];
        // Independent Python fractions.Fraction calculation. Seed = 101. For each window
        // rescan all 10 absolute changes D, let N be absolute endpoint displacement,
        // and use rational gain ((6*D + 56*N)/(93*D))^2. Round only the output.
        decimal[] reference =
        [
            101m, 100.991675338189386056m, 100.785011760592175114m,
            100.421297809528984125m, 100.429102159569051102m, 100.474753333390581447m,
            100.472777252918612325m, 100.470809397547463054m, 100.485499056662770180m,
            100.504289903461260210m,
        ];
        KaufmanAdaptiveMovingAverage kama = new();
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < prices.Length; i++)
            {
                kama.UpdateRaw(prices[i]);
                Assert.Equal(i >= 9, kama.IsInitialized);
                if (i == 9) { Assert.Equal(101m, kama.Value); }
                if (i >= 10) { Assert.Equal(reference[i - 10], kama.Value, 16); }
            }

            kama.Reset();
            Assert.Equal(0, kama.Count);
            Assert.False(kama.HasInputs);
        }
    }

    [Fact]
    public void Overflow_does_not_rotate_either_window()
    {
        KaufmanAdaptiveMovingAverage k = new(2, 2, 3);
        k.UpdateRaw(10m);
        k.UpdateRaw(12m);
        Assert.Throws<OverflowException>(() => k.UpdateRaw(decimal.MinValue));
        Assert.Equal(11m, k.Value);
        k.UpdateRaw(10m);
        Assert.Equal(10.75m, k.Value);
    }

    [Fact]
    public void Factory_and_invalid_parameters()
    {
        BuiltinIndicatorFactory factory = new();
        var k = Assert.IsType<KaufmanAdaptiveMovingAverage>(factory.Create("kama",
            new Dictionary<string, string> { ["period"] = "4", ["priceType"] = "Bid" }));
        Assert.Equal(4, k.Period);
        Assert.Equal(PriceType.Bid, k.PriceType);
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(1, 0, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KaufmanAdaptiveMovingAverage(1, 3, 3));
    }
}
