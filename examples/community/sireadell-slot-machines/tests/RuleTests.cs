namespace Sireadell.SlotMachines.Tests;

public sealed class RuleTests
{
    private static double[] Weekly(double rate, int weeks = 40) => [.. Enumerable.Range(0, (weeks * 7) + 1).Select(d => 100 * Math.Exp(rate * d / 7))];

    [Fact]
    public void A_steady_payout_is_believed_but_pulled_towards_zero()
    {
        (double mean, _) = Rule.Belief(Market.Of(Weekly(0.05)), 0);
        double weight = (1 - Math.Pow(Rule.Memory, 40)) / (1 - Rule.Memory);
        Assert.Equal(0.05 * weight / (weight + Rule.PriorWeeks), mean, 9);
    }

    [Fact]
    public void More_weeks_make_the_belief_surer()
    {
        Candle[][] rows = Market.Wander(1, 400, 3);
        Assert.True(Rule.Belief(Market.ToHistory(rows), 0).Spread < Rule.Belief(Market.ToHistory(rows[..99]), 0).Spread);
    }

    [Fact]
    public void Old_weeks_fade()
    {
        double[] early = [.. Weekly(0.05, 20), .. Enumerable.Repeat(100 * Math.Exp(1.0), 140)];
        double[] late = [.. Enumerable.Repeat(100.0, 140), .. Weekly(0.05, 20)];
        History history = Market.Of(early, late);
        Assert.True(Rule.Belief(history, 1).Mean > Rule.Belief(history, 0).Mean);
    }

    [Fact]
    public void Greedy_always_takes_the_best_belief_and_the_rule_tries_others_sometimes()
    {
        Candle[][] rows = Market.Wander(6, 300, 2);
        HashSet<int> greedy = [], tried = [];
        History history = Market.ToHistory(rows);
        foreach (int seed in Enumerable.Range(1, 60))
        {
            double[] g = new Rule(Mode.Greedy, seed).Shares(history);
            double[] r = new Rule(Mode.Rule, seed).Shares(history);
            greedy.UnionWith(Enumerable.Range(0, 6).Where(c => g[c] > 0));
            tried.UnionWith(Enumerable.Range(0, 6).Where(c => r[c] > 0));
        }

        Assert.Equal(Rule.Play, greedy.Count);
        Assert.True(tried.Count > Rule.Play);
    }

    [Fact]
    public void A_clear_winner_is_played_nearly_every_time()
    {
        Candle[][] rows = Market.Wander(6, 300, 2);
        double lift = 1;
        foreach (Candle[] row in rows)
        {
            lift *= 1.02;
            row[3] = Market.Make(row[3].Open * lift, row[3].Close * lift);
        }

        History history = Market.ToHistory(rows);
        Assert.InRange(Enumerable.Range(1, 200).Count(s => new Rule(Mode.Rule, s).Shares(history)[3] > 0), 195, 200);
    }

    [Fact]
    public void The_same_seed_and_day_draw_the_same()
    {
        History history = Market.ToHistory(Market.Wander(6, 200, 1));
        Assert.Equal(new Rule(Mode.Rule, 5).Shares(history), new Rule(Mode.Rule, 5).Shares(history));
    }
}
