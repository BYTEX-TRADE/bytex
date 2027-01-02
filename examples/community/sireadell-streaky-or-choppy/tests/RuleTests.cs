namespace Sireadell.StreakyOrChoppy.Tests;

public sealed class RuleTests
{
    private static double[] Path(Func<int, double> change)
    {
        double price = 100;
        return [.. Enumerable.Range(0, Rule.Window + 1).Select(d => d == 0 ? price : price *= 1 + change(d))];
    }

    [Fact]
    public void The_test_by_hand()
    {
        // + + - - + -: three rises, three falls, four runs. Expected 2*3*3/6 + 1 = 4, so nothing extra.
        Assert.Equal(0, Rule.Extra([1, 1, -1, -1, 1, -1]), 12);

        // + + + - - -: two runs. Variance 18 * 12 / (36 * 5) = 1.2.
        Assert.Equal(-2 / Math.Sqrt(1.2), Rule.Extra([1, 1, 1, -1, -1, -1]), 12);
        Assert.Equal(2 / Math.Sqrt(1.2), Rule.Extra([1, -1, 1, -1, 1, -1]), 12);
    }

    [Fact]
    public void Only_signs_count_and_days_without_a_change_do_not() =>
        Assert.Equal(Rule.Extra([1, 1, -1, 1, -1, -1]), Rule.Extra([0.001, 9, 0, -3, 5, 0, -0.01, -7]), 12);

    [Fact]
    public void Coin_tosses_average_zero_with_a_spread_of_one()
    {
        Random random = new(12);
        double[] z = [.. Enumerable.Range(0, 5000).Select(_ => Rule.Extra(Enumerable.Range(0, Rule.Window).Select(_ => random.NextDouble() - 0.5)))];
        Assert.InRange(z.Average(), -0.06, 0.06);
        Assert.InRange(Math.Sqrt(z.Average(v => v * v)), 0.95, 1.05);
    }

    [Fact]
    public void A_streaky_coin_is_followed_and_a_choppy_one_is_not()
    {
        // Streaky: ten days up, ten days down, and the last ten are up or down. Choppy: up and down in turn, with a drift.
        double[] streakyUp = Path(d => ((60 - d) / 10) % 2 == 0 ? 0.01 : -0.01);
        double[] streakyDown = Path(d => ((60 - d) / 10) % 2 == 0 ? -0.01 : 0.01);
        double[] choppyUp = Path(d => d % 2 == 0 ? 0.02 : -0.01);
        double[] choppyDown = Path(d => d % 2 == 0 ? 0.01 : -0.02);
        History history = Market.Of(streakyUp, streakyDown, choppyUp, choppyDown);
        Assert.Equal([0.25, 0, 0, 0.25], new Rule(Mode.Rule, 1).Shares(history));
        Assert.Equal([0, 0.25, 0.25, 0], new Rule(Mode.Swapped, 1).Shares(history));
        Assert.Equal([0.25, 0, 0.25, 0], new Rule(Mode.Follow, 1).Shares(history));
        Assert.Equal([0, 0.25, 0, 0.25], new Rule(Mode.Against, 1).Shares(history));
    }

    [Fact]
    public void A_coin_that_only_rose_is_streaky() => Assert.Equal(double.NegativeInfinity, Rule.Extra([1, 2, 3]));
}
