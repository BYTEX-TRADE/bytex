namespace Sireadell.LotteryTicket.Tests;

public sealed class RuleTests
{
    /// <summary>Four coins over 60 days. Each is flat but for one jump, or for a steady zigzag.</summary>
    private static History Four()
    {
        double[] flat = [.. Enumerable.Repeat(100.0, 60)];
        double[] jump = [.. Enumerable.Range(0, 60).Select(d => d < 50 ? 100.0 : 130.0)];
        double[] old = [.. Enumerable.Range(0, 60).Select(d => d < 5 ? 100.0 : 200.0)];
        double[] crash = [.. Enumerable.Range(0, 60).Select(d => d < 50 ? 100.0 : 40.0)];
        return Market.Of(flat, jump, old, crash);
    }

    private static double[] On(Mode mode, History history) => new Rule(mode, history.Today.DayNumber).Decide(history)!;

    [Fact]
    public void The_biggest_day_is_the_biggest_gain_and_a_crash_is_not_one()
    {
        History history = Four();
        Assert.Equal(0.0, Rule.BestDay(history, 0), 9);
        Assert.Equal(0.3, Rule.BestDay(history, 1), 9);
        Assert.Equal(0.0, Rule.BestDay(history, 3), 9);
    }

    [Fact]
    public void A_jump_older_than_the_window_is_forgotten() => Assert.Equal(0.0, Rule.BestDay(Four(), 2), 9);

    [Fact]
    public void The_rule_leaves_out_the_coin_that_jumped_and_the_control_holds_it()
    {
        Assert.Equal([0.5, 0, 0.5, 0], On(Mode.Rule, Four()));
        Assert.Equal(0.5, On(Mode.Tickets, Four())[1]);
    }

    [Fact]
    public void The_calm_control_also_leaves_out_the_coin_that_crashed()
    {
        Assert.Equal([0.5, 0, 0.5, 0], On(Mode.Calm, Four()));
        Assert.True(Rule.Swing(Four(), 3) > Rule.Swing(Four(), 1));
    }

    [Fact]
    public void Everything_is_equal_parts() => Assert.Equal([0.25, 0.25, 0.25, 0.25], On(Mode.Everything, Four()));

    [Fact]
    public void It_decides_once_in_four_weeks()
    {
        Candle[][] rows = Market.Wander(4, 200, 1);
        int decisions = Enumerable.Range(1, 200).Count(n => new Rule(Mode.Rule, 1).Decide(Market.ToHistory(rows[..n])) is not null);
        Assert.InRange(decisions, 6, 7);
    }
}
