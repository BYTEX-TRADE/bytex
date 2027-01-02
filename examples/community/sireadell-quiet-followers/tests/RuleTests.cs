namespace Sireadell.QuietFollowers.Tests;

public sealed class RuleTests
{
    /// <summary>Coins that answer a shared move by the given strength and add a move of their own.</summary>
    private static History Followers(params (double Strength, double Own)[] coins)
    {
        Random random = new(6);
        double[] price = [.. coins.Select(_ => 100.0)];
        History history = new(coins.Length);
        for (int day = 0; day <= Rule.Window; day++)
        {
            double shared = 0.04 * (random.NextDouble() - 0.5);
            history.Add(Market.First.AddDays(day), [.. coins.Select((c, i) =>
            {
                double open = price[i];
                return Market.Make(open, price[i] *= 1 + (c.Strength * shared) + (c.Own * (random.NextDouble() - 0.5)));
            })]);
        }

        return history;
    }

    [Fact]
    public void Betas_without_own_moves_are_the_strengths_over_their_average()
    {
        History history = Followers((0.5, 0), (1, 0), (1.5, 0));
        Assert.Equal(0.5, Rule.Beta(history, 0), 9);
        Assert.Equal(1.0, Rule.Beta(history, 1), 9);
        Assert.Equal(1.5, Rule.Beta(history, 2), 9);
    }

    [Fact]
    public void Betas_of_all_coins_average_one()
    {
        History history = Market.ToHistory(Market.Wander(6, Rule.Window + 1, 4));
        Assert.Equal(1.0, Enumerable.Range(0, 6).Average(c => Rule.Beta(history, c)), 9);
    }

    [Fact]
    public void A_coin_can_swing_hard_and_follow_little()
    {
        // Coin 0 goes its own wild way, coin 1 is calm but follows, coin 2 follows hard.
        History history = Followers((0.1, 0.05), (0.8, 0), (2, 0), (2, 0), (2, 0), (2, 0), (2, 0), (2, 0), (2, 0));
        double[] quiet = new Rule(Mode.Rule, 1).Shares(history);
        double[] calm = new Rule(Mode.Calm, 1).Shares(history);
        Assert.True(Rule.Beta(history, 0) < Rule.Beta(history, 1));
        Assert.True(quiet[0] > 0 && quiet[1] > 0);
        Assert.True(calm[1] > 0);
    }

    [Fact]
    public void Each_mode_holds_a_third_of_the_coins_and_quiet_and_loud_share_none()
    {
        History history = Market.ToHistory(Market.Wander(6, Rule.Window + 1, 4));
        double[] quiet = new Rule(Mode.Rule, 1).Shares(history);
        double[] loud = new Rule(Mode.Loud, 1).Shares(history);
        Assert.Equal(2, quiet.Count(s => s == 0.5));
        Assert.Equal(2, loud.Count(s => s == 0.5));
        Assert.DoesNotContain(quiet.Zip(loud), p => p.First > 0 && p.Second > 0);
    }

    [Fact]
    public void A_flat_market_gives_no_beta() => Assert.Equal(0, Rule.Beta(Followers((0, 0), (0, 0), (0, 0)), 0));
}
