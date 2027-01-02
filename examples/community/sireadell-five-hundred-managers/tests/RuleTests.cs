namespace Sireadell.FiveHundredManagers.Tests;

public sealed class RuleTests
{
    private static History Two() => Market.Of([100, 200, 100, 200, 100], [100, 100, 100, 100, 100]);

    [Fact]
    public void A_mix_earns_from_resetting_even_when_both_prices_end_where_they_began()
    {
        // Half and half: 1.5 on a day that doubles, 0.75 on a day that halves, twice each.
        Assert.Equal(Math.Log(1.5 * 0.75 * 1.5 * 0.75), Rule.LogWealth(Two(), [0.5, 0.5]), 12);
        Assert.Equal(0, Rule.LogWealth(Two(), [1, 0]), 12);
        Assert.Equal(0, Rule.LogWealth(Two(), [0, 1]), 12);
    }

    [Fact]
    public void Every_mix_divides_exactly_one_dollar_and_no_coin_is_favoured()
    {
        double[][] mixes = Rule.Draw(4, 1);
        Assert.All(mixes, m => Assert.Equal(1.0, m.Sum(), 9));
        Assert.All(mixes, m => Assert.All(m, p => Assert.InRange(p, 0, 1)));
        Assert.All(Enumerable.Range(0, 4), c => Assert.InRange(mixes.Average(m => m[c]), 0.22, 0.28));
    }

    [Fact]
    public void Money_moves_towards_the_managers_who_earned_it()
    {
        double[] up = [.. Enumerable.Range(0, 120).Select(d => 100 * Math.Pow(1.02, d))];
        double[] flat = [.. Enumerable.Repeat(100.0, 120)];
        double[] shares = new Rule(Mode.Rule, 1).Shares(Market.Of(up, flat));
        Assert.Equal(1.0, shares.Sum(), 9);
        Assert.True(shares[0] > 0.6);
        Assert.True(new Rule(Mode.Winner, 1).Shares(Market.Of(up, flat))[0] > shares[0]);
    }

    [Fact]
    public void The_wealth_of_the_rule_is_the_average_wealth_of_its_managers()
    {
        // Cover's identity: following the weighted mix day by day earns exactly the mean of all managers.
        Candle[][] rows = Market.Wander(3, 60, 4);
        double wealth = 1;
        for (int day = 1; day < 60; day++)
        {
            double[] shares = new Rule(Mode.Rule, 1).Shares(Market.ToHistory(rows[..day]));
            wealth *= Enumerable.Range(0, 3).Sum(c => shares[c] * rows[day][c].Close / rows[day - 1][c].Close);
        }

        double mean = Rule.Draw(3, 1).Average(m => Math.Exp(Rule.LogWealth(Market.ToHistory(rows), m)));
        Assert.Equal(mean, wealth, 9);
    }

    [Fact]
    public void The_same_seed_hires_the_same_managers() => Assert.Equal(Rule.Draw(5, 3)[17], Rule.Draw(5, 3)[17]);
}
