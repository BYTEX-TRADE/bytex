namespace Sireadell.SinceTheBreak.Tests;

public sealed class RuleTests
{
    private static double[] Normal(int seed, Func<int, (double Mean, double Spread)> law)
    {
        Random random = new(seed);
        return [.. Enumerable.Range(0, Rule.Window).Select(i =>
            law(i).Mean + (law(i).Spread * Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble())))];
    }

    [Theory]
    [InlineData(40)]
    [InlineData(100)]
    [InlineData(200)]
    public void It_finds_a_change_of_drift(int days)
    {
        double[] changes = Normal(days, i => (i >= Rule.Window - days ? 0.04 : -0.02, 0.02));
        Assert.InRange(Rule.SinceBreak(changes), days - 4, days + 4);
    }

    [Fact]
    public void It_finds_a_change_in_the_size_of_swings() =>
        Assert.InRange(Rule.SinceBreak(Normal(3, i => (0, i >= 220 ? 0.05 : 0.01))), 72, 88);

    [Fact]
    public void Without_a_break_it_uses_nearly_everything() =>
        Assert.InRange(Rule.SinceBreak(Normal(8, _ => (0.001, 0.02))), Rule.Window - 30, Rule.Window);

    [Fact]
    public void The_size_of_all_changes_does_not_matter()
    {
        double[] changes = Normal(4, i => (i >= 240 ? 0.03 : -0.01, 0.02));
        Assert.Equal(Rule.SinceBreak(changes), Rule.SinceBreak([.. changes.Select(c => c * 7)]));
    }

    [Fact]
    public void A_flat_coin_has_no_break() => Assert.Equal(Rule.Window, Rule.SinceBreak(new double[Rule.Window]));

    [Fact]
    public void The_rule_trusts_the_new_trend_while_the_fixed_control_still_sees_the_old_one()
    {
        // 260 days down hard, then 40 up. Over the last 100 days the coin is still lower.
        double[] changes = Normal(5, i => (i >= 260 ? 0.02 : -0.03, 0.01));
        double price = 1000;
        History history = Market.Of([price, .. changes.Select(c => price *= Math.Exp(c))]);
        Assert.Equal([1], new Rule(Mode.Rule, 1).Shares(history));
        Assert.Equal([0], new Rule(Mode.Fixed, 1).Shares(history));
        Assert.Equal([0], new Rule(Mode.Opposite, 1).Shares(history));
    }
}
