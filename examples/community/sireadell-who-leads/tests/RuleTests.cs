namespace Sireadell.WhoLeads.Tests;

public sealed class RuleTests
{
    /// <summary>Coin 0 moves by chance and the others do the same one day later.</summary>
    private static History OneLeader(double lastWeek = 0)
    {
        Random random = new(5);
        int days = Rule.Window + 10;
        double[] lead = new double[days];
        double[][] rest = [new double[days], new double[days], new double[days]];
        double p = 100, before = 0;
        double[] q = [50, 60, 70];
        for (int d = 0; d < days; d++)
        {
            double r = d >= days - 7 ? lastWeek : 0.05 * (random.NextDouble() - 0.5);
            p *= 1 + r;
            lead[d] = p;
            for (int i = 0; i < 3; i++)
            {
                q[i] *= d >= days - 7 ? 0.999 : 1 + before + (0.005 * (random.NextDouble() - 0.5));
                rest[i][d] = q[i];
            }

            before = r;
        }

        return Market.Of(lead, rest[0], rest[1], rest[2]);
    }

    [Fact]
    public void The_coin_that_others_copy_a_day_later_gets_the_highest_rank()
    {
        double[] rank = Rule.Rank(Rule.Following(OneLeader()));
        Assert.Equal(1.0, rank.Sum(), 9);
        Assert.All(rank[1..], r => Assert.True(rank[0] > 1.5 * r));
    }

    [Fact]
    public void Two_coins_that_follow_each_other_rank_the_same() =>
        Assert.Equal([0.5, 0.5], Rule.Rank(new double[,] { { 0, 0.4 }, { 0.9, 0 } }).Select(x => Math.Round(x, 9)));

    [Fact]
    public void Ranks_of_a_small_web_by_hand()
    {
        // 1 and 2 follow 0, and 0 follows 1. With damping d: r2 = (1-d)/3, r0 = (1-d)/3 + d(r1+r2), r1 = (1-d)/3 + d r0.
        double[] rank = Rule.Rank(new double[,] { { 0, 1, 0 }, { 1, 0, 0 }, { 1, 0, 0 } });
        const double d = Rule.Damping;
        double b = (1 - d) / 3;
        double r0 = (b + (d * b) + (d * b)) / (1 - (d * d));
        Assert.Equal(b, rank[2], 6);
        Assert.Equal(r0, rank[0], 6);
        Assert.Equal(b + (d * r0), rank[1], 6);
    }

    [Fact]
    public void The_leader_decides_even_when_the_average_says_no()
    {
        // In the last week the leader gains a little every day and the other three lose a little.
        History history = OneLeader(0.0021);
        Assert.Equal([0.25, 0.25, 0.25, 0.25], new Rule(Mode.Rule, 1).Shares(history));
        Assert.Equal([0.25, 0.25, 0.25, 0.25], new Rule(Mode.First, 1).Shares(history));
        Assert.Equal([0, 0, 0, 0], new Rule(Mode.Average, 1).Shares(history));
    }

    [Fact]
    public void A_leader_that_falls_sends_everything_to_dollars() => Assert.Equal([0, 0, 0, 0], new Rule(Mode.Rule, 1).Shares(OneLeader(-0.01)));
}
