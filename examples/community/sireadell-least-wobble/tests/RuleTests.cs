namespace Sireadell.LeastWobble.Tests;

public sealed class RuleTests
{
    private static double Variance(double[,] cov, double[] share)
    {
        double sum = 0;
        for (int a = 0; a < share.Length; a++)
        {
            for (int b = 0; b < share.Length; b++)
            {
                sum += share[a] * share[b] * cov[a, b];
            }
        }

        return sum;
    }

    [Fact]
    public void Two_unrelated_coins_split_by_one_over_their_variance()
    {
        double[] share = Rule.Calmest(new double[,] { { 1, 0 }, { 0, 3 } });
        Assert.Equal(0.75, share[0], 6);
        Assert.Equal(0.25, share[1], 6);
    }

    [Fact]
    public void A_coin_that_only_adds_risk_gets_nothing()
    {
        // The second coin follows the first, only twice as hard. A short would help, and there is none.
        double[] share = Rule.Calmest(new double[,] { { 1, 1.9 }, { 1.9, 4 } });
        Assert.Equal([1.0, 0.0], share);
    }

    [Fact]
    public void A_wilder_coin_that_goes_its_own_way_is_preferred_to_a_twin()
    {
        // Coins 0 and 1 are near twins. Coin 2 swings more but is unrelated. Alone, coin 1 looks better than coin 2.
        double[,] cov = { { 1, 0.95, 0 }, { 0.95, 1.1, 0 }, { 0, 0, 1.5 } };
        double[] share = Rule.Calmest(cov);
        Assert.True(share[2] > share[1]);
    }

    [Fact]
    public void No_random_mix_is_calmer()
    {
        double[,] cov = Rule.Covariance(Market.ToHistory(Market.Wander(6, Rule.Window + 1, 11)));
        double[] share = Rule.Calmest(cov);
        Assert.Equal(1.0, share.Sum(), 9);
        Assert.All(share, s => Assert.InRange(s, 0, 1));
        double best = Variance(cov, share);
        Random random = new(5);
        for (int i = 0; i < 5000; i++)
        {
            double[] other = [.. share.Select(_ => -Math.Log(1 - random.NextDouble()))];
            double sum = other.Sum();
            Assert.True(Variance(cov, [.. other.Select(o => o / sum)]) >= best * (1 - 1e-9));
        }
    }

    [Fact]
    public void Covariance_of_a_coin_and_its_mirror_by_hand()
    {
        double[] up = new double[Rule.Window + 1];
        double[] down = new double[Rule.Window + 1];
        up[0] = down[0] = 100;
        for (int i = 1; i < up.Length; i++)
        {
            double r = i % 2 == 0 ? 0.01 : -0.01;
            up[i] = up[i - 1] * (1 + r);
            down[i] = down[i - 1] * (1 - r);
        }

        double[,] cov = Rule.Covariance(Market.Of(up, down));
        double expected = 0.0001 * Rule.Window / (Rule.Window - 1);
        Assert.Equal(expected, cov[0, 0], 10);
        Assert.Equal(-expected, cov[0, 1], 10);
    }

    [Fact]
    public void The_controls_split_as_they_say()
    {
        History history = Market.ToHistory(Market.Wander(4, Rule.Window + 1, 3));
        double[,] cov = Rule.Covariance(history);
        double[] alone = new Rule(Mode.Alone, 1).Shares(history);
        Assert.Equal(cov[1, 1] / cov[0, 0], alone[0] / alone[1], 9);
        Assert.Equal(1.0, alone.Sum(), 9);
        Assert.Equal([0.25, 0.25, 0.25, 0.25], new Rule(Mode.Everything, 1).Shares(history));
    }
}
