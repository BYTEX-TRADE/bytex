namespace Sireadell.SameMonthLastYears.Tests;

public sealed class RuleTests
{
    /// <summary>Coins that gain a given share a day in March and another in all other months, over two years from 1 January 2020.</summary>
    private static History Years(int days, params (double March, double Else)[] coins) => Market.Of([.. coins.Select(c =>
    {
        double price = 100;
        return Enumerable.Range(0, days).Select(d => price *= 1 + (Market.First.AddDays(d).Month == 3 ? c.March : c.Else)).ToArray();
    })]);

    // 2020 has 366 days, so 28 February 2021 is day 424, counted from 0.
    private const int ToEndOfFebruary2021 = 425;

    [Fact]
    public void One_earlier_march_is_found_and_measured_from_its_first_open_to_its_last_close()
    {
        History history = Years(ToEndOfFebruary2021, (0.01, 0));
        Assert.Equal(new DateOnly(2021, 2, 28), history.Today);
        double change = Assert.Single(Rule.Changes(history, 0, 3, same: true));
        Assert.Equal(Math.Pow(1.01, 31) - 1, change, 9);
        Assert.Equal(13, Rule.Changes(history, 0, 3, same: false).Length);
    }

    [Fact]
    public void A_month_that_is_not_over_is_not_counted()
    {
        History history = Years(ToEndOfFebruary2021 + 10, (0.01, 0));
        Assert.Single(Rule.Changes(history, 0, 3, same: true));
    }

    [Fact]
    public void A_month_that_began_before_the_history_is_not_counted()
    {
        History history = new(1);
        for (DateOnly day = new(2020, 3, 5); day <= new DateOnly(2020, 4, 30); day = day.AddDays(1))
        {
            history.Add(day, [Market.Make(1, 1)]);
        }

        Assert.Empty(Rule.Changes(history, 0, 3, same: true));
        Assert.Single(Rule.Changes(history, 0, 4, same: true));
    }

    [Fact]
    public void The_rule_takes_the_coin_with_the_good_march_and_the_control_the_one_with_the_good_year()
    {
        History history = Years(ToEndOfFebruary2021, (0.01, -0.001), (-0.01, 0.002), (-0.001, 0));
        Assert.Equal([1, 0, 0], new Rule(Mode.Rule, 1).Shares(history));
        Assert.Equal([0, 1, 0], new Rule(Mode.Others, 1).Shares(history));
        Assert.Equal([0, 1, 0], new Rule(Mode.Worst, 1).Shares(history));
    }

    [Fact]
    public void It_decides_on_the_last_day_of_a_month_and_only_with_an_earlier_year()
    {
        Rule rule = new(Mode.Rule, 1);
        Assert.Null(rule.Decide(Years(60, (0.01, 0), (0, 0), (0, 0))));
        Assert.NotNull(rule.Decide(Years(ToEndOfFebruary2021, (0.01, 0), (0, 0), (0, 0))));
        Assert.Null(rule.Decide(Years(ToEndOfFebruary2021 - 1, (0.01, 0), (0, 0), (0, 0))));
    }
}
