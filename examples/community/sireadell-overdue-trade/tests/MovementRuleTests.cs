namespace Sireadell.OverdueTrade.Tests;

// The look-back and the clock on closes written by hand. With a stop of 8 % and a target of 12.5 % the budget is
// 0.08 x 0.125 = 0.01 of the price squared: exactly 100 at a price of 100.
public sealed class MovementRuleTests
{
    private const decimal Stop = 0.08m;
    private const decimal Target = 0.125m;

    [Fact]
    public void The_budget_is_the_stop_distance_times_the_target_distance()
    {
        // At 50,000: the stop is 4,000 away and the target 8,000 away.
        Assert.Equal(32_000_000m, MovementRule.Budget(50_000m, 0.08m, 0.16m));
        Assert.Equal(100m, MovementRule.Budget(100m, Stop, Target));
    }

    [Fact]
    public void The_window_goes_back_until_the_squared_changes_fill_the_budget()
    {
        // Changes from the end: +5, +2, -4, +3, +3, -5, +4, -3, +5. Squares: 25, 4, 16, 9, 9, 25, 16, ...
        // Running total: 25, 29, 45, 54, 63, 88, 104. The seventh reaches 100.
        decimal[] closes = [90, 95, 92, 96, 91, 94, 97, 93, 95, 100];

        Assert.Equal(7, MovementRule.ChangesIn(closes, 100m));
        Assert.Equal(7, MovementRule.ChangesIn(closes, 104m));      // reached exactly
        Assert.Null(MovementRule.ChangesIn(closes, 1_000m));        // the data runs out
        Assert.Null(MovementRule.ChangesIn(closes, 100m, cap: 6));  // the cap comes first
    }

    [Fact]
    public void A_first_close_above_the_window_is_an_entry()
    {
        // The window is 92, 96, 91, 94, 97, 93, 95. 100 is above all of it, and 95 was not above what came before it.
        Assert.True(MovementRule.IsEntry([90, 95, 92, 96, 91, 94, 97, 93, 95, 100], Stop, Target));
    }

    [Fact]
    public void A_second_high_in_a_row_is_not_a_new_entry()
    {
        // The window is 92, 96, 91, 94, 97, 93, 98. The close before the last, 98, was already above the rest.
        Assert.False(MovementRule.IsEntry([90, 95, 92, 96, 91, 94, 97, 93, 98, 100], Stop, Target));
    }

    [Fact]
    public void A_close_below_an_earlier_one_of_the_window_is_not_an_entry()
    {
        // Budget at 96 is 92.16. The squares, from the end 1, 4, 16, 9, 9, 25, 16, 9, 25, reach it at the ninth: 114.
        Assert.False(MovementRule.IsEntry([90, 95, 92, 96, 91, 94, 97, 93, 95, 96], Stop, Target));
    }

    [Fact]
    public void Too_little_data_gives_no_entry()
    {
        // With 10 % and 20 % the budget is 200 and all nine changes add up to 138.
        Assert.False(MovementRule.IsEntry([90, 95, 92, 96, 91, 94, 97, 93, 95, 100], 0.10m, 0.20m));
        Assert.False(MovementRule.IsEntry([100], Stop, Target));
        Assert.False(MovementRule.IsEntry([], Stop, Target));
    }

    [Fact]
    public void One_candle_that_uses_the_whole_budget_is_compared_with_the_close_before_it()
    {
        // Down 12: 144 against a budget of 77.44. Up 12: 144 against 125.44. Only the second is a high.
        Assert.False(MovementRule.IsEntry([100, 100, 88], Stop, Target));
        Assert.True(MovementRule.IsEntry([100, 100, 112], Stop, Target));
    }

    [Fact]
    public void The_position_risks_two_percent_and_never_costs_more_than_the_cap()
    {
        Assert.Equal(0.25m, MovementRule.Share(0.02m, 0.08m, 0.25m));
        Assert.Equal(0.20m, MovementRule.Share(0.02m, 0.10m, 0.25m));
        Assert.Equal(0.25m, MovementRule.Share(0.02m, 0.06m, 0.25m));   // one third, capped
    }

    [Fact]
    public void The_clock_counts_from_the_fill_price()
    {
        // Entry 100, closes 104, 101, 107: 16 + 9 + 36 = 61. Then 100.5: 42.25 more makes 103.25, over 100.
        TradeClock clock = new(100m);
        clock.Add(104m);
        clock.Add(101m);
        clock.Add(107m);
        Assert.Equal(61m, clock.Used);
        Assert.False(clock.IsOverdue(ExitClock.Movement, Stop, Target, 1m, 0));

        clock.Add(100.5m);
        Assert.Equal(103.25m, clock.Used);
        Assert.True(clock.IsOverdue(ExitClock.Movement, Stop, Target, 1m, 0));
        Assert.False(clock.IsOverdue(ExitClock.Movement, Stop, Target, 1.5m, 0));
        Assert.True(clock.IsOverdue(ExitClock.Bars, Stop, Target, 1m, 4));
        Assert.False(clock.IsOverdue(ExitClock.Bars, Stop, Target, 1m, 5));
        Assert.False(clock.IsOverdue(ExitClock.None, Stop, Target, 1m, 1));
    }
}
