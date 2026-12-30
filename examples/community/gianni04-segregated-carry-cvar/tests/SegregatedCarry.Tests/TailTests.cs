namespace SegregatedCarry.Tests;

public sealed class TailTests
{
    private static decimal[] UpTo(int n) => Enumerable.Range(1, n).Select(i => (decimal)i).ToArray();

    // Losses 1..n, confidence in thousandths. ES = num / den, worked by hand from k = ceil(n*a).
    [Theory]
    [InlineData(10, 950, 10, 10, 1)]
    [InlineData(10, 990, 10, 10, 1)]
    [InlineData(10, 900, 9, 10, 1)]
    [InlineData(10, 850, 9, 29, 3)]
    [InlineData(10, 500, 5, 8, 1)]
    [InlineData(20, 950, 19, 20, 1)]
    [InlineData(20, 990, 20, 20, 1)]
    [InlineData(20, 975, 20, 20, 1)]
    [InlineData(20, 900, 18, 39, 2)]
    [InlineData(20, 925, 19, 59, 3)]
    [InlineData(99, 990, 99, 99, 1)]
    [InlineData(99, 950, 95, 48025, 495)]
    [InlineData(100, 990, 99, 100, 1)]
    [InlineData(100, 950, 95, 98, 1)]
    [InlineData(100, 975, 98, 496, 5)]
    [InlineData(101, 990, 100, 10200, 101)]
    [InlineData(101, 950, 96, 49980, 505)]
    [InlineData(250, 990, 248, 1246, 5)]
    [InlineData(250, 950, 238, 6106, 25)]
    [InlineData(3, 500, 2, 8, 3)]
    public void Hand_computed_var_and_es(int n, int permille, int var, int num, int den)
    {
        decimal[] x = UpTo(n);
        Assert.Equal((decimal)var, TailStatistics.ValueAtRisk(x, permille / 1000m));
        Assert.Equal((decimal)num / den, TailStatistics.ExpectedShortfall(x, permille / 1000m), 20);
    }

    [Theory]
    [InlineData(-7, 500)]
    [InlineData(0, 950)]
    [InlineData(3, 990)]
    [InlineData(3, 999)]
    [InlineData(123456, 1)]
    public void One_observation_is_both_var_and_es(int value, int permille)
    {
        decimal[] x = [value];
        Assert.Equal((decimal)value, TailStatistics.ValueAtRisk(x, permille / 1000m));
        Assert.Equal((decimal)value, TailStatistics.ExpectedShortfall(x, permille / 1000m), 20);
    }

    [Theory]
    [InlineData(new[] { 5, 5, 5, 5 }, 900, 5, 5)]
    [InlineData(new[] { 1, 1, 1, 9, 9 }, 600, 1, 9)]
    [InlineData(new[] { 1, 9, 9, 9, 9 }, 600, 9, 9)]
    [InlineData(new[] { -3, -3, -3, -1 }, 500, -3, -2)]
    [InlineData(new[] { 0, 0, 0, 0, 0, 0, 0, 0, 0, 10 }, 900, 0, 10)]
    [InlineData(new[] { 2, 4, 4, 4 }, 750, 4, 4)]
    public void Ties(int[] values, int permille, int var, int es)
    {
        decimal[] x = TailStatistics.Sorted(values.Select(v => (decimal)v));
        Assert.Equal((decimal)var, TailStatistics.ValueAtRisk(x, permille / 1000m));
        Assert.Equal((decimal)es, TailStatistics.ExpectedShortfall(x, permille / 1000m), 20);
    }

    [Fact]
    public void Empty_sample_is_zero()
    {
        Assert.Equal(0m, TailStatistics.ValueAtRisk([], 0.99m));
        Assert.Equal(0m, TailStatistics.ExpectedShortfall([], 0.99m));
    }

    [Fact]
    public void Sorted_is_ascending_and_keeps_the_input()
    {
        decimal[] input = [3m, -1m, 2m, -1m];
        Assert.Equal([-1m, -1m, 2m, 3m], TailStatistics.Sorted(input));
        Assert.Equal([3m, -1m, 2m, -1m], input);
    }

    private static readonly decimal[] Levels = [0.5m, 0.75m, 0.9m, 0.95m, 0.975m, 0.99m, 0.999m];

    private static decimal[] Sample(int seed)
    {
        var r = new Random(seed);
        int n = 1 + r.Next(0, seed % 2 == 0 ? 40 : 400);
        // every third sample is coarse, so it is full of ties
        return TailStatistics.Sorted(Enumerable.Range(0, n).Select(_ => seed % 3 == 0 ? r.Next(-3, 4) : r.Next(-1_000_000, 1_000_001) / 10_000_000m));
    }

    public static TheoryData<int> Seeds() => new(Enumerable.Range(1, 24));

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Es_dominates_var_and_both_grow_with_confidence(int seed)
    {
        decimal[] x = Sample(seed);
        decimal var = decimal.MinValue, es = decimal.MinValue;
        foreach (decimal a in Levels)
        {
            decimal v = TailStatistics.ValueAtRisk(x, a), e = TailStatistics.ExpectedShortfall(x, a);
            Assert.True(e >= v - 1e-20m, $"ES {e} < VaR {v} at {a}");
            Assert.True(v >= var && e >= es - 1e-20m, $"not monotone at {a}");
            Assert.InRange(e, x[0] - 1e-20m, x[^1] + 1e-20m);
            (var, es) = (v, e);
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Translation_and_scale_equivariance(int seed)
    {
        decimal[] x = Sample(seed);
        decimal shift = (seed - 12) / 7m, scale = seed / 3m;
        shift = decimal.Round(shift, 8);
        scale = decimal.Round(scale, 8);
        foreach (decimal a in Levels)
        {
            decimal[] moved = TailStatistics.Sorted(x.Select(v => (v * scale) + shift));
            Assert.Equal((TailStatistics.ValueAtRisk(x, a) * scale) + shift, TailStatistics.ValueAtRisk(moved, a), 18);
            Assert.Equal((TailStatistics.ExpectedShortfall(x, a) * scale) + shift, TailStatistics.ExpectedShortfall(moved, a), 15);
        }
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Order_of_the_input_is_irrelevant(int seed)
    {
        decimal[] x = Sample(seed), shuffled = x.ToArray();
        new Random(seed + 1000).Shuffle(shuffled);
        foreach (decimal a in Levels)
        {
            Assert.Equal(TailStatistics.ValueAtRisk(x, a), TailStatistics.ValueAtRisk(TailStatistics.Sorted(shuffled), a));
            Assert.Equal(TailStatistics.ExpectedShortfall(x, a), TailStatistics.ExpectedShortfall(TailStatistics.Sorted(shuffled), a));
        }
    }

    /// <summary>Rockafellar-Uryasev: ES = min over c of c + E[(L - c)+] / (1 - a); the minimum is attained at a sample point.</summary>
    private static decimal RockafellarUryasev(decimal[] x, decimal a) =>
        x.Min(c => c + (x.Sum(l => Math.Max(l - c, 0m)) / (x.Length * (1m - a))));

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Matches_the_rockafellar_uryasev_minimisation(int seed)
    {
        decimal[] x = Sample(seed);
        foreach (decimal a in Levels)
        {
            Assert.Equal(RockafellarUryasev(x, a), TailStatistics.ExpectedShortfall(x, a), 14);
            decimal var = TailStatistics.ValueAtRisk(x, a);
            // VaR is the smallest sample point whose empirical distribution function reaches a
            Assert.Equal(x.First(v => x.Count(w => w <= v) >= x.Length * a), var);
        }
    }
}
