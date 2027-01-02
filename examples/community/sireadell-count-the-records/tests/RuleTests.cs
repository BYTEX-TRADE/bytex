namespace Sireadell.CountTheRecords.Tests;

public sealed class RuleTests
{
    private static double[] Line(Func<int, double> price) => [.. Enumerable.Range(0, Rule.Window + 1).Select(price)];

    [Fact]
    public void Chances_of_two_steps_by_hand()
    {
        // Up up: 3 records. Up down, and down then up past the start or not: counted over all equally likely paths.
        Assert.Equal(0.25, Rule.Chance(3, 2), 12);
        Assert.Equal(0.375, Rule.Chance(2, 2), 12);
        Assert.Equal(0.375, Rule.Chance(1, 2), 12);
    }

    [Fact]
    public void Chances_add_up_to_one() => Assert.Equal(1.0, Enumerable.Range(1, 101).Sum(m => Rule.Chance(m, 100)), 9);

    [Fact]
    public void The_threshold_is_the_first_count_that_is_rare_enough()
    {
        int m = Rule.Threshold(100, 0.10);
        Assert.True(Enumerable.Range(m, 102 - m).Sum(k => Rule.Chance(k, 100)) <= 0.10);
        Assert.True(Enumerable.Range(m - 1, 103 - m).Sum(k => Rule.Chance(k, 100)) > 0.10);
    }

    [Fact]
    public void Made_up_tosses_reach_it_about_as_often_as_the_formula_says()
    {
        Random random = new(7);
        int m = Rule.Threshold(Rule.Window, Rule.Rare);
        double said = Enumerable.Range(m, Rule.Window + 2 - m).Sum(k => Rule.Chance(k, Rule.Window));
        int hits = 0;
        for (int i = 0; i < 4000; i++)
        {
            double price = 1000;
            History one = Market.Of(Line(d => d == 0 ? price : price += random.NextDouble() - 0.5));
            hits += Rule.Records(one, 0) >= m ? 1 : 0;
        }

        Assert.InRange(hits / 4000.0, said - 0.02, said + 0.02);
    }

    [Fact]
    public void One_jump_is_one_record_and_a_steady_climb_is_many()
    {
        History history = Market.Of(Line(d => d < 50 ? 100 : 200), Line(d => 100 + d), Line(d => 200 - d));
        Assert.Equal(2, Rule.Records(history, 0));
        Assert.Equal(101, Rule.Records(history, 1));
        Assert.Equal(1, Rule.Records(history, 2));
        Assert.Equal(101, Rule.Records(history, 2, lows: true));
    }

    [Fact]
    public void The_rule_takes_the_steady_coin_and_the_climb_control_the_one_that_jumped()
    {
        History history = Market.Of(Line(d => d < 50 ? 100 : 300), Line(d => 100 + d), Line(d => 200 - d), Line(_ => 100));
        Assert.Equal([0, 0.25, 0, 0], new Rule(Mode.Rule, 1).Shares(history));
        Assert.Equal([0.25, 0, 0, 0], new Rule(Mode.Climb, 1).Shares(history));
        Assert.Equal([0, 0, 0.25, 0], new Rule(Mode.Lows, 1).Shares(history));
    }
}
