namespace Sireadell.YoungTrends.Tests;

public sealed class RuleTests
{
    /// <summary>Flat at 100, then above for some days, and then perhaps below again.</summary>
    private static double[] Up(int days, int below = 0) => [.. Enumerable.Range(0, 200).Select(d => d >= 200 - below ? 90.0 : d >= 200 - below - days ? 110.0 : 100.0)];

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(30, 30)]
    [InlineData(31, 31)]
    [InlineData(60, 31)]
    public void Age_counts_the_days_above_the_average_and_stops_just_past_young(int days, int age) =>
        Assert.Equal(age, Rule.Age(Market.Of(Up(days)), 0));

    [Fact]
    public void One_close_below_starts_the_count_again()
    {
        Assert.Equal(0, Rule.Age(Market.Of(Up(20, below: 1)), 0));
        double[] dip = Up(20);
        dip[^4] = 90;
        Assert.Equal(3, Rule.Age(Market.Of(dip), 0));
    }

    [Fact]
    public void A_close_at_the_average_is_not_above_it() => Assert.Equal(0, Rule.Age(Market.Of(Up(0)), 0));

    [Fact]
    public void Each_mode_holds_what_it_says()
    {
        History history = Market.Of(Up(0), Up(5), Up(30), Up(31));
        Assert.Equal([0, 0.25, 0.25, 0], new Rule(Mode.Rule, 1).Shares(history));
        Assert.Equal([0, 0, 0, 0.25], new Rule(Mode.Old, 1).Shares(history));
        Assert.Equal([0, 0.25, 0.25, 0.25], new Rule(Mode.Any, 1).Shares(history));
        Assert.Equal([0.25, 0.25, 0.25, 0.25], new Rule(Mode.Everything, 1).Shares(history));
    }

    [Fact]
    public void Young_and_old_together_are_any()
    {
        History history = Market.ToHistory(Market.Wander(6, 400, 3));
        double[] young = new Rule(Mode.Rule, 1).Shares(history);
        double[] old = new Rule(Mode.Old, 1).Shares(history);
        Assert.Equal(new Rule(Mode.Any, 1).Shares(history), young.Zip(old, (a, b) => a + b));
    }
}
