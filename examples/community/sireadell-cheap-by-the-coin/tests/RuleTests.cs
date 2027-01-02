namespace Sireadell.CheapByTheCoin.Tests;

public sealed class RuleTests
{
    // Six coins over three days. The cheapest two change on the last day.
    private static readonly double[][] Prices =
    [
        [50_000, 51_000, 52_000],
        [0.02, 0.02, 9],
        [3, 3, 3],
        [0.5, 0.5, 0.6],
        [200, 190, 180],
        [7, 7, 0.1],
    ];

    [Fact]
    public void The_rule_takes_the_lowest_price_of_one_coin_today() =>
        Assert.Equal([0, 0, 0, 0.5, 0, 0.5], new Rule(Mode.Rule, 1).Shares(Market.Of(Prices)));

    [Fact]
    public void The_dear_control_takes_the_highest() =>
        Assert.Equal([0.5, 0, 0, 0, 0.5, 0], new Rule(Mode.Dear, 1).Shares(Market.Of(Prices)));

    [Fact]
    public void The_first_control_keeps_what_was_cheapest_on_the_first_day() =>
        Assert.Equal([0, 0.5, 0, 0.5, 0, 0], new Rule(Mode.First, 1).Shares(Market.Of(Prices)));

    [Fact]
    public void Splitting_a_coin_in_a_thousand_changes_the_rule_and_nothing_else()
    {
        // The same coin in smaller pieces is the same value, and that is the whole point.
        double[][] split = [[.. Prices[0].Select(p => p / 1_000_000)], .. Prices[1..]];
        Assert.Equal(0.5, new Rule(Mode.Rule, 1).Shares(Market.Of(split))[0]);
    }

    [Fact]
    public void It_decides_every_28_days()
    {
        Rule rule = new(Mode.Rule, 9);
        Assert.Equal(3, Enumerable.Range(1, 84).Count(days => rule.Decide(Market.ToHistory(Market.Wander(3, days, 1))) is not null));
    }
}
