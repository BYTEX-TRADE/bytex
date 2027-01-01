namespace SegregatedCarry.Tests;

public sealed class RiskTests
{
    private static decimal D(string s) => Paths.Dec(s);

    [Theory]
    [InlineData("100", "100", "0.05", "1")]
    [InlineData("101", "100", "0.05", "1")]
    [InlineData("97.5", "100", "0.05", "0.5")]
    [InlineData("96", "100", "0.05", "0.2")]
    [InlineData("95", "100", "0.05", "0")]
    [InlineData("80", "100", "0.05", "0")]
    [InlineData("99999.99", "100000", "0.05", "0.999998")]
    [InlineData("90", "100", "0.20", "0.5")]
    [InlineData("50", "0", "0.05", "0")]
    [InlineData("50", "-1", "0.05", "0")]
    public void Grossman_zhou(string equity, string peak, string limit, string expected) =>
        Assert.Equal(D(expected), RiskEngine.GrossmanZhou(D(equity), D(peak), D(limit)));

    [Theory]
    [InlineData("100000", "0.01", "0.02", "50000")]
    [InlineData("100000", "0.01", "0.005", "200000")]
    [InlineData("0", "0.01", "0.005", "0")]
    [InlineData("100000", "0.01", "0", "max")]
    [InlineData("100000", "0.01", "-0.001", "max")]
    public void Basis_cap(string equity, string limit, string cvar, string expected) =>
        Assert.Equal(expected == "max" ? decimal.MaxValue : D(expected), RiskEngine.BasisCap(D(equity), D(limit), D(cvar)));

    [Theory]
    [InlineData("20", "0.4", "100", "0.196")]
    [InlineData("0", "0.4", "100", "-0.004")]
    [InlineData("-5", "0", "100", "-0.05")]
    [InlineData("10", "0", "0", "max")]
    [InlineData("10", "0", "-1", "max")]
    public void Buffer(string equity, string maintenance, string notional, string expected) =>
        Assert.Equal(expected == "max" ? decimal.MaxValue : D(expected), RiskEngine.Buffer(D(equity), D(maintenance), D(notional)));

    public static TheoryData<int> Books() => new(Enumerable.Range(1, 60));

    /// <summary>Proof: close f, pay the fee on the closed notional, maintenance falls pro rata, and the buffer is exactly the target.</summary>
    [Theory]
    [MemberData(nameof(Books))]
    public void Closing_the_trim_fraction_restores_the_buffer(int seed)
    {
        var r = new Random(seed);
        decimal notional = r.Next(1_000, 2_000_000) / 10m, maintenance = notional * r.Next(4, 6) / 1000m;
        decimal restore = r.Next(2, 90) / 100m, fee = r.Next(0, 20) / 10_000m;
        // equity strictly between what closing everything needs and what the target needs, so 0 < f < 1
        decimal low = notional * fee, high = (restore * notional) + maintenance;
        decimal equity = low + ((high - low) * r.Next(1, 100) / 100m);

        decimal f = RiskEngine.LarTrimFraction(equity, maintenance, notional, restore, fee);

        Assert.InRange(f, 0.0000001m, 0.9999999m);
        decimal after = RiskEngine.Buffer(equity - (f * notional * fee), (1m - f) * maintenance, (1m - f) * notional);
        Assert.True(Math.Abs(after - restore) < 1e-20m, $"{after} vs {restore}, f={f}");
    }

    [Theory]
    [InlineData("50", "0.4", "100", "0.3", "0.001", "0")]    // already above
    [InlineData("30.4", "0.4", "100", "0.3", "0.001", "0")]  // exactly at the target
    [InlineData("0", "0.4", "100", "0.3", "0.001", "1")]     // nothing left
    [InlineData("-10", "0.4", "100", "0.3", "0.001", "1")]
    [InlineData("0.005", "0", "100", "0.0001", "0.001", "1")] // the fee alone exceeds the need
    [InlineData("10", "0.4", "0", "0.3", "0.001", "0")]      // no position
    [InlineData("10", "0.4", "-5", "0.3", "0.001", "0")]
    public void Trim_fraction_edges(string equity, string maintenance, string notional, string restore, string fee, string expected) =>
        Assert.Equal(D(expected), RiskEngine.LarTrimFraction(D(equity), D(maintenance), D(notional), D(restore), D(fee)));

    [Theory]
    [MemberData(nameof(Books))]
    public void Weights_are_a_distribution(int seed)
    {
        var r = new Random(seed);
        int n = 1 + (seed % 4);
        decimal[] carry = Enumerable.Range(0, n).Select(_ => r.Next(-5, 20) / 10_000m).ToArray();
        decimal[] cvar = Enumerable.Range(0, n).Select(_ => r.Next(-5, 300) / 10_000m).ToArray();
        decimal[] w = RiskEngine.Weights(carry, cvar, equal: false);
        Assert.Equal(n, w.Length);
        Assert.All(w, v => Assert.InRange(v, 0m, 1m));
        Assert.Equal(1m, w.Sum(), 20);
        if (carry.Any(c => c > 0m))
        {
            Assert.All(Enumerable.Range(0, n).Where(i => carry[i] <= 0m), i => Assert.Equal(0m, w[i]));
        }

        Assert.All(RiskEngine.Weights(carry, cvar, equal: true), v => Assert.Equal(1m / n, v, 20));
    }

    [Theory]
    [InlineData("0.001", "0.001", "0.02", "0.01", "0.6666666666666666666666666667")] // score carry/cvar 0.05 vs 0.1 => 1/3, 2/3
    [InlineData("0", "0", "0.02", "0.01", "0.5")]                                   // no carry anywhere: equal
    [InlineData("-1", "-1", "0.02", "0.01", "0.5")]
    [InlineData("0.001", "0.001", "0", "-0.5", "0.5")]                              // both floored at 1 bp
    [InlineData("0.001", "0.003", "0.0001", "0.00001", "0.75")]
    public void Weights_second_asset(string c0, string c1, string v0, string v1, string second) =>
        Assert.Equal(D(second), RiskEngine.Weights([D(c0), D(c1)], [D(v0), D(v1)], equal: false)[1], 20);

    [Theory]
    [InlineData("1.2345", "0.001", "1.234", "1.235")]
    [InlineData("1.234", "0.001", "1.234", "1.234")]
    [InlineData("0.0004", "0.001", "0", "0.001")]
    [InlineData("0", "0.001", "0", "0")]
    [InlineData("7.9", "1", "7", "8")]
    [InlineData("123.456", "0.01", "123.45", "123.46")]
    [InlineData("-1.5", "1", "-2", "-1")]
    [InlineData("5", "3", "3", "6")]
    public void Lattice(string quantity, string step, string down, string up)
    {
        Assert.Equal(D(down), RiskEngine.Lattice(D(quantity), D(step), up: false));
        Assert.Equal(D(up), RiskEngine.Lattice(D(quantity), D(step), up: true));
    }
}
