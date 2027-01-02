namespace Sireadell.OneBigTrade.Tests;

public sealed class RuleTests
{
    /// <summary>Coins that follow one shared move and their own, mixed by the given part, which may change on some day.</summary>
    private static History Mixed(int coins, int days, Func<int, double> part, double size = 0.04)
    {
        Random random = new(8);
        double[] price = [.. Enumerable.Repeat(100.0, coins)];
        History history = new(coins);
        for (int day = 0; day < days; day++)
        {
            double shared = random.NextDouble() - 0.5;
            Candle[] row = new Candle[coins];
            for (int c = 0; c < coins; c++)
            {
                double open = price[c];
                price[c] *= 1 + (size * ((part(day) * shared) + ((1 - part(day)) * (random.NextDouble() - 0.5))));
                row[c] = Market.Make(open, price[c]);
            }

            history.Add(Market.First.AddDays(day), row);
        }

        return history;
    }

    [Fact]
    public void Largest_eigenvalue_by_hand()
    {
        Assert.Equal(1.5, Rule.Largest(new double[,] { { 1, 0.5 }, { 0.5, 1 } }), 9);
        Assert.Equal(1.5, Rule.Largest(new double[,] { { 1, -0.5 }, { -0.5, 1 } }), 9);

        // Three coins with the same link r to each other: 1 + 2r.
        Assert.Equal(2.2, Rule.Largest(new double[,] { { 1, 0.6, 0.6 }, { 0.6, 1, 0.6 }, { 0.6, 0.6, 1 } }), 9);
    }

    [Fact]
    public void Coins_that_move_as_one_share_everything_and_strangers_little()
    {
        Assert.Equal(1.0, Rule.Shared(Mixed(4, 80, _ => 1), 0), 9);
        Assert.InRange(Rule.Shared(Mixed(4, 80, _ => 0), 0), 0.25, 0.45);
    }

    [Fact]
    public void The_measure_does_not_care_how_large_the_moves_are()
    {
        double small = Rule.Shared(Mixed(4, 80, _ => 0.5, 0.001), 0);
        double large = Rule.Shared(Mixed(4, 80, _ => 0.5, 0.01), 0);
        Assert.Equal(small, large, 3);
        Assert.True(Rule.Loudness(Mixed(4, 80, _ => 0.5, 0.01), 0) > 50 * Rule.Loudness(Mixed(4, 80, _ => 0.5, 0.001), 0));
    }

    [Fact]
    public void The_rule_leaves_when_the_coins_fall_into_step_and_the_opposite_comes()
    {
        History history = Mixed(4, Rule.Needed + 10, day => day > Rule.Needed - 20 ? 1 : 0.2);
        Assert.Equal([0, 0, 0, 0], new Rule(Mode.Rule, 1).Shares(history));
        Assert.Equal([0.25, 0.25, 0.25, 0.25], new Rule(Mode.Opposite, 1).Shares(history));
        Assert.Equal([0.25, 0.25, 0.25, 0.25], new Rule(Mode.Everything, 1).Shares(history));
    }

    [Fact]
    public void An_earlier_measure_is_the_one_a_shorter_history_gives()
    {
        History longer = Mixed(3, 100, _ => 0.5);
        History shorter = Mixed(3, 93, _ => 0.5);
        Assert.Equal(Rule.Shared(shorter, 0), Rule.Shared(longer, 7), 9);
    }
}
