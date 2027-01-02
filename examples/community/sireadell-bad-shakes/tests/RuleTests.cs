namespace Sireadell.BadShakes.Tests;

public sealed class RuleTests
{
    private static double[] Path(Func<int, double> change)
    {
        double price = 100;
        return [.. Enumerable.Range(0, Rule.Window + 1).Select(d => d == 0 ? price : price *= 1 + change(d))];
    }

    [Fact]
    public void Balance_by_hand()
    {
        // One rise of 2 % and one fall of 1 %: (4 - 1) / (4 + 1).
        History history = Market.Of(Path(d => d == 3 ? 0.02 : d == 9 ? -0.01 : 0), Path(_ => 0.01), Path(_ => -0.01), Path(_ => 0));
        Assert.Equal(0.6, Rule.Balance(history, 0), 9);
        Assert.Equal(1, Rule.Balance(history, 1), 9);
        Assert.Equal(-1, Rule.Balance(history, 2), 9);
        Assert.Equal(0, Rule.Balance(history, 3));
    }

    [Fact]
    public void A_coin_can_rise_and_still_have_shaken_badly()
    {
        // Small gains on most days and one crash. It ends higher, and its swings were mostly the crash.
        History history = Market.Of(Path(d => d == 10 ? -0.10 : 0.006));
        Assert.True(history.Close(0) > history.Close(0, Rule.Window));
        Assert.True(Rule.Balance(history, 0) < -0.8);
    }

    [Fact]
    public void The_rule_and_the_controls_pick_what_they_say()
    {
        History history = Market.Of(
            Path(d => d == 10 ? -0.10 : 0.006),
            Path(d => d == 10 ? 0.10 : -0.006),
            Path(d => d % 2 == 0 ? 0.01 : -0.016));
        Assert.Equal([1, 0, 0], new Rule(Mode.Rule, 1).Shares(history));
        Assert.Equal([0, 1, 0], new Rule(Mode.Good, 1).Shares(history));
        Assert.Equal([0, 0, 1], new Rule(Mode.Losers, 1).Shares(history));
    }

    [Fact]
    public void The_size_of_all_swings_does_not_matter()
    {
        History history = Market.Of(Path(d => d % 3 == 0 ? 0.01 : -0.01), Path(d => d % 3 == 0 ? 0.05 : -0.05));
        Assert.Equal(Rule.Balance(history, 0), Rule.Balance(history, 1), 9);
    }

    [Fact]
    public void It_decides_every_28_days()
    {
        Rule rule = new(Mode.Everything, 5);
        int decisions = Enumerable.Range(0, 56).Count(i => rule.Decide(Market.ToHistory(Market.Wander(3, 40 + i, 1))) is not null);
        Assert.Equal(2, decisions);
    }
}
