namespace Sireadell.YesterdaysNews.Tests;

public sealed class RuleTests
{
    /// <summary>Four coins. The first doubles its volume in the last 28 days, the second halves it. Prices differ too.</summary>
    private static History Four(double scale = 1)
    {
        History history = new(4);
        for (int d = 0; d < Rule.Now + Rule.Habit; d++)
        {
            bool now = d >= Rule.Habit;
            history.Add(Market.First.AddDays(d),
            [
                Market.Make(100, 100, scale * (now ? 200 : 100)),
                Market.Make(100, now ? 150 : 100, scale * (now ? 50 : 100)),
                Market.Make(100, now ? 50 : 100, scale * (now ? 75 : 100)),
                Market.Make(100, now ? 120 : 100, scale * (now ? 75 : 100)),
            ]);
        }

        return history;
    }

    [Fact]
    public void Attention_is_the_change_of_a_coins_part_by_hand()
    {
        // Parts were a quarter each. Now they are 200, 50, 75 and 75 of 400.
        double[] attention = Rule.Attention(Four());
        Assert.Equal([2.0, 0.5, 0.75, 0.75], attention.Select(a => Math.Round(a, 9)));
    }

    [Fact]
    public void A_busier_market_as_a_whole_changes_nothing() =>
        Assert.Equal(Rule.Attention(Four()).Select(a => Math.Round(a, 9)), Rule.Attention(Four(1000)).Select(a => Math.Round(a, 9)));

    [Fact]
    public void The_rule_holds_the_forgotten_and_the_control_the_crowded()
    {
        Assert.Equal([0, 0.5, 0.5, 0], new Rule(Mode.Rule, 1).Shares(Four()));
        Assert.Equal(0.5, new Rule(Mode.Crowded, 1).Shares(Four())[0]);
    }

    [Fact]
    public void The_losers_control_looks_at_prices_only()
    {
        // The change is measured from the last habit day to today.
        History history = new(2);
        for (int d = 0; d < Rule.Now + Rule.Habit; d++)
        {
            double a = d >= Rule.Habit ? 80 : 100;
            history.Add(Market.First.AddDays(d), [Market.Make(a, a, d >= Rule.Habit ? 500 : 100), Market.Make(100, 100, 100)]);
        }

        Assert.Equal([1, 0], new Rule(Mode.Losers, 1).Shares(history));
        Assert.Equal([0, 1], new Rule(Mode.Rule, 1).Shares(history));
    }

    [Fact]
    public void It_waits_until_the_habit_is_known()
    {
        Candle[][] rows = Market.Wander(4, 300, 1);
        int first = Enumerable.Range(1, 300).First(n => new Rule(Mode.Rule, 1).Decide(Market.ToHistory(rows[..n])) is not null);
        Assert.InRange(first, Rule.Now + Rule.Habit, Rule.Now + Rule.Habit + Rule.Every);
    }
}
