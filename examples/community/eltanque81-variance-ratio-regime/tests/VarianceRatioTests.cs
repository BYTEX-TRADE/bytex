using Xunit;

namespace Bytex.Community.VarianceRatioRegime.Tests;

public sealed class VarianceRatioTests
{
    // Returns +10%, +10%, -10%, -10% (n = 4, q = 2), worked by hand:
    //   mu = 0, varA = (4 x 0.01) / 3 = 0.04 / 3
    //   two-bar sums: 0.2, 0.0, -0.2 -> sum of squares 0.08, m = 2 x 3 x (1 - 2/4) = 3, varC = 0.08 / 3
    //   VR = 2; phi = 2 x 3 x 1 / (3 x 2 x 4) = 0.25, z = (2 - 1) / 0.5 = 2
    [Fact]
    public void Persistent_returns_give_the_hand_computed_ratio_and_z()
    {
        var vr = new VarianceRatio(window: 4, horizon: 2);
        foreach (decimal close in new[] { 100m, 110m, 121m, 108.9m, 98.01m })
        {
            vr.Update(close);
        }

        Assert.True(vr.IsReady);
        Assert.Equal(2m, decimal.Round(vr.Ratio, 20));
        Assert.Equal(2m, decimal.Round(vr.ZScore, 12));
        Assert.Equal(-0.2m, decimal.Round(vr.RecentMove, 20));
    }

    // Returns +10%, -10%, +10%, -10%: every two-bar sum is 0, so varC = 0, VR = 0 and z = -1 / 0.5 = -2.
    [Fact]
    public void Alternating_returns_give_a_ratio_of_zero()
    {
        var vr = new VarianceRatio(window: 4, horizon: 2);
        foreach (decimal close in new[] { 100m, 110m, 99m, 108.9m, 98.01m })
        {
            vr.Update(close);
        }

        Assert.Equal(0m, decimal.Round(vr.Ratio, 20));
        Assert.Equal(-2m, decimal.Round(vr.ZScore, 12));
    }

    [Fact]
    public void Is_not_ready_until_the_window_is_full()
    {
        var vr = new VarianceRatio(window: 4, horizon: 2);
        foreach (decimal close in new[] { 100m, 101m, 102m, 103m })
        {
            vr.Update(close);
            Assert.False(vr.IsReady);
            Assert.Equal(1m, vr.Ratio);
        }

        vr.Update(104m);
        Assert.True(vr.IsReady);
    }

    [Fact]
    public void A_flat_market_reads_as_a_random_walk()
    {
        var vr = new VarianceRatio(window: 4, horizon: 2);
        for (int i = 0; i < 10; i++)
        {
            vr.Update(100m);
        }

        Assert.Equal(1m, vr.Ratio);
        Assert.Equal(0m, vr.ZScore);
    }

    // The rolling buffer must forget old returns: after many updates the value equals a
    // reference computed from scratch, by the textbook formula, on the last n returns only.
    [Fact]
    public void Rolling_value_matches_a_from_scratch_reference()
    {
        const int n = 60;
        const int q = 5;
        var vr = new VarianceRatio(n, q);
        var closes = SeededPath(seed: 42, count: 400, phi: 0.2);

        foreach (decimal close in closes)
        {
            vr.Update(close);
        }

        (double expectedRatio, double expectedZ) = Reference(closes, n, q);
        Assert.Equal(expectedRatio, (double)vr.Ratio, 9);
        Assert.Equal(expectedZ, (double)vr.ZScore, 7);
    }

    [Theory]
    [InlineData(0.5, true)]
    [InlineData(-0.5, false)]
    public void Autocorrelated_returns_move_the_ratio_the_right_way(double phi, bool trending)
    {
        var vr = new VarianceRatio(window: 336, horizon: 8);
        foreach (decimal close in SeededPath(seed: 7, count: 400, phi: phi))
        {
            vr.Update(close);
        }

        if (trending)
        {
            Assert.True(vr.Ratio > 1m && vr.ZScore > 2m, $"VR {vr.Ratio}, z {vr.ZScore}");
        }
        else
        {
            Assert.True(vr.Ratio < 1m && vr.ZScore < -2m, $"VR {vr.Ratio}, z {vr.ZScore}");
        }
    }

    [Fact]
    public void Uncorrelated_returns_stay_near_one()
    {
        var vr = new VarianceRatio(window: 336, horizon: 8);
        foreach (decimal close in SeededPath(seed: 3, count: 400, phi: 0.0))
        {
            vr.Update(close);
        }

        Assert.InRange((double)vr.ZScore, -3.0, 3.0);
    }

    [Fact]
    public void Rejects_a_window_shorter_than_two_horizons_and_a_horizon_below_two()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VarianceRatio(window: 7, horizon: 4));
        Assert.Throws<ArgumentOutOfRangeException>(() => new VarianceRatio(window: 10, horizon: 1));
    }

    [Fact]
    public void Reset_forgets_everything()
    {
        var vr = new VarianceRatio(window: 4, horizon: 2);
        foreach (decimal close in new[] { 100m, 110m, 121m, 108.9m, 98.01m })
        {
            vr.Update(close);
        }

        vr.Reset();
        Assert.False(vr.IsReady);
        Assert.Equal(1m, vr.Ratio);
        Assert.Equal(0m, vr.ZScore);
    }

    /// <summary>An AR(1) return path, r_t = phi r_(t-1) + e_t, rounded to cents like real closes.</summary>
    private static List<decimal> SeededPath(int seed, int count, double phi)
    {
        var random = new Random(seed);
        var closes = new List<decimal> { 50000m };
        double previous = 0;
        double price = 50000;
        for (int i = 1; i < count; i++)
        {
            double noise = (random.NextDouble() - 0.5) * 0.02;
            double r = (phi * previous) + noise;
            previous = r;
            price *= 1 + r;
            closes.Add(Math.Round((decimal)price, 2));
        }

        return closes;
    }

    /// <summary>Lo-MacKinlay (1988), written straight from the definitions, in double.</summary>
    private static (double Ratio, double Z) Reference(IReadOnlyList<decimal> closes, int n, int q)
    {
        var r = new List<double>();
        for (int i = closes.Count - n; i < closes.Count; i++)
        {
            r.Add((double)((closes[i] / closes[i - 1]) - 1m));
        }

        double mu = r.Average();
        double varA = r.Sum(x => (x - mu) * (x - mu)) / (n - 1);

        double sumSq = 0;
        for (int start = 0; start + q <= n; start++)
        {
            double s = r.Skip(start).Take(q).Sum();
            sumSq += (s - (q * mu)) * (s - (q * mu));
        }

        double m = q * (n - q + 1.0) * (1.0 - ((double)q / n));
        double ratio = sumSq / m / varA;
        double phiVar = 2.0 * ((2.0 * q) - 1) * (q - 1) / (3.0 * q * n);
        return (ratio, (ratio - 1) / Math.Sqrt(phiVar));
    }
}
