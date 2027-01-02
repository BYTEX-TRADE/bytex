namespace Sireadell.SeenBefore.Tests;

public sealed class RuleTests
{
    /// <summary>Daily closes from weekly changes: each week moves on its last day.</summary>
    private static double[] Weeks(IEnumerable<double> changes)
    {
        double price = 100;
        List<double> closes = [price];
        foreach (double change in changes)
        {
            closes.AddRange(Enumerable.Repeat(price, 6));
            closes.Add(price *= 1 + change);
        }

        return [.. closes];
    }

    [Fact]
    public void A_shape_by_hand()
    {
        (double[] shape, double size) = Rule.Shape(Market.Of(Weeks([0.01, 0.01, -0.01, 0.03])), 0, 0);
        Assert.Equal(Math.Sqrt(0.0003), size, 9);
        Assert.Equal(new[] { 3, -1, 1, 1 }.Select(x => x / Math.Sqrt(3)), shape, (a, b) => Math.Abs(a - b) < 1e-9);
    }

    [Fact]
    public void The_same_shape_scores_one_at_any_size_and_its_mirror_minus_one()
    {
        double[] small = Rule.Shape(Market.Of(Weeks([0.01, 0.01, -0.01, 0.03])), 0, 0).Shape;
        double[] large = Rule.Shape(Market.Of(Weeks([0.05, 0.05, -0.05, 0.15])), 0, 0).Shape;
        double[] mirror = Rule.Shape(Market.Of(Weeks([-0.01, -0.01, 0.01, -0.03])), 0, 0).Shape;
        Assert.Equal(1, Rule.Alike(small, large), 9);
        Assert.Equal(-1, Rule.Alike(small, mirror), 9);
    }

    [Fact]
    public void Only_weeks_that_are_over_are_asked()
    {
        // Seven weekly changes: shapes end after weeks 4, 5 and 6, and what followed is the change of weeks 5, 6 and 7.
        double[] changes = [0.01, 0.02, 0.01, -0.02, 0.03, -0.01, 0.04];
        List<(double[] Shape, double Next)> past = Rule.Past(Market.Of(Weeks(changes)));
        Assert.Equal(3, past.Count);
        double size = Math.Sqrt(((0.03 * 0.03) + (0.02 * 0.02) + (0.01 * 0.01) + (0.01 * 0.01)) / 4);
        Assert.Equal(0.04 / size, past[0].Next, 9);
    }

    [Fact]
    public void It_learns_what_followed_the_shape()
    {
        // Three ups and a down in turn, again and again. After three ups comes the down, and after the down an up.
        double[] Cycle(int weeks) => Weeks(Enumerable.Range(0, weeks).Select(w => w % 4 == 3 ? -0.03 : 0.02));
        Assert.Equal([0], new Rule(Mode.Rule, 1).Shares(Market.Of(Cycle(103))));
        Assert.Equal([1], new Rule(Mode.Rule, 1).Shares(Market.Of(Cycle(104))));
        Assert.Equal([1], new Rule(Mode.Any, 1).Shares(Market.Of(Cycle(103))));
    }

    [Fact]
    public void The_unlike_control_asks_the_other_end()
    {
        History history = Market.Of(Weeks(Enumerable.Range(0, 104).Select(w => w % 4 == 3 ? -0.03 : 0.02)));
        Assert.Equal([1], new Rule(Mode.Rule, 1).Shares(history));
        List<(double[] Shape, double Next)> past = Rule.Past(history);
        double[] now = Rule.Shape(history, 0, 0).Shape;
        double expected = past.OrderBy(p => Rule.Alike(p.Shape, now)).Take(Rule.Cases).Average(p => p.Next);
        Assert.Equal([expected > 0 ? 1 : 0], new Rule(Mode.Unlike, 1).Shares(history));
    }
}
