namespace Sireadell.StrangeDays.Tests;

public sealed class RuleTests
{
    /// <summary>Two coins that move as one, give or take a little, and then one last day with the given changes.</summary>
    private static History Twins(double first, double second)
    {
        Random random = new(4);
        double a = 100, b = 100;
        List<double> x = [a], y = [b];
        for (int i = 0; i < Rule.Usual; i++)
        {
            double move = 0.06 * (random.NextDouble() - 0.5);
            x.Add(a *= 1 + move);
            y.Add(b *= 1 + move + (0.004 * (random.NextDouble() - 0.5)));
        }

        x.Add(a * (1 + first));
        y.Add(b * (1 + second));
        return Market.Of([.. x], [.. y]);
    }

    [Fact]
    public void Distance_by_hand()
    {
        Assert.Equal(4 + 1, Rule.Distance(new double[,] { { 1, 0 }, { 0, 4 } }, [2, 2]), 12);

        // The inverse of (2 1; 1 2) is (2 -1; -1 2) / 3.
        Assert.Equal(6.0 / 3, Rule.Distance(new double[,] { { 2, 1 }, { 1, 2 } }, [1, -1]), 12);
        Assert.Equal(2.0 / 3, Rule.Distance(new double[,] { { 2, 1 }, { 1, 2 } }, [1, 1]), 12);
    }

    [Fact]
    public void Twins_that_part_are_stranger_than_twins_that_jump_together()
    {
        History apart = Twins(0.01, -0.01);
        History together = Twins(0.03, 0.03);
        Assert.True(Rule.Strangeness(apart, 0) > 10 * Rule.Strangeness(together, 0));
        Assert.True(Rule.Size(apart, 0) < Rule.Size(together, 0));
    }

    [Fact]
    public void A_usual_day_scores_about_the_number_of_coins()
    {
        History history = Market.ToHistory(Market.Wander(6, 700, 9));
        double average = Enumerable.Range(0, 500).Average(ago => Rule.Strangeness(history, ago));
        Assert.InRange(average, 5.4, 7.6);
    }

    [Fact]
    public void The_day_itself_and_later_days_do_not_say_what_is_usual()
    {
        History history = Market.ToHistory(Market.Wander(3, Rule.Needed + 5, 2));
        History shorter = Market.ToHistory(Market.Wander(3, Rule.Needed, 2));
        Assert.Equal(Rule.Strangeness(shorter, 0), Rule.Strangeness(history, 5), 9);
    }

    [Fact]
    public void After_a_wild_stretch_the_rule_and_the_size_control_leave_and_the_opposite_comes()
    {
        Candle[][] rows = Market.Wander(4, Rule.Needed, 6);
        for (int day = Rule.Needed - 5; day < Rule.Needed; day++)
        {
            double pull = day % 2 == 0 ? 1.3 : 0.8;
            rows[day] = [.. rows[day - 1].Select((c, i) => Market.Make(c.Close, c.Close * (i % 2 == 0 ? pull : 1 / pull)))];
        }

        History history = Market.ToHistory(rows);
        Assert.Equal([0, 0, 0, 0], new Rule(Mode.Rule, 1).Shares(history));
        Assert.Equal([0, 0, 0, 0], new Rule(Mode.Size, 1).Shares(history));
        Assert.Equal([0.25, 0.25, 0.25, 0.25], new Rule(Mode.Opposite, 1).Shares(history));
        Assert.Equal([0.25, 0.25, 0.25, 0.25], new Rule(Mode.Everything, 1).Shares(history));
    }
}
