namespace Sireadell.DrawdownFloor.Tests;

// Every expected figure below is worked out by hand from the rule in the README: floor = f x best equity of the
// window, hold m x (equity - floor), capped at the exposure limit, never below zero.
public sealed class FloorRuleTests
{
    private const long Day = 86_400_000_000_000L;

    [Fact]
    public void At_the_best_equity_it_holds_the_multiplier_times_the_gap_to_the_floor()
    {
        FloorRule rule = new(multiplier: 4m, floorFraction: 0.90m, maxExposure: 0.95m, peakWindowDays: 30m);
        rule.Update(0, 100_000m);

        Assert.Equal(100_000m, rule.Peak);
        Assert.Equal(90_000m, rule.Floor);
        Assert.Equal(40_000m, rule.Target(100_000m));   // 4 x (100,000 - 90,000)
    }

    [Fact]
    public void Below_the_best_it_holds_less_and_at_the_floor_it_holds_nothing()
    {
        FloorRule rule = new(4m, 0.90m, 0.95m, 30m);
        rule.Update(0, 100_000m);
        rule.Update(1, 95_000m);

        Assert.Equal(90_000m, rule.Floor);               // the best is still 100,000
        Assert.Equal(20_000m, rule.Target(95_000m));     // 4 x 5,000
        Assert.Equal(0m, rule.Target(90_000m));
        Assert.Equal(0m, rule.Target(85_000m));          // below the floor: nothing, not a negative holding
    }

    [Fact]
    public void A_new_best_raises_the_floor()
    {
        FloorRule rule = new(4m, 0.90m, 0.95m, 30m);
        rule.Update(0, 100_000m);
        rule.Update(1, 120_000m);

        Assert.Equal(108_000m, rule.Floor);
        Assert.Equal(48_000m, rule.Target(120_000m));
    }

    [Fact]
    public void The_cap_bounds_the_holding_when_the_multiplier_would_ask_for_more_than_the_account()
    {
        FloorRule rule = new(multiplier: 20m, floorFraction: 0.90m, maxExposure: 0.95m, peakWindowDays: 0m);
        rule.Update(0, 100_000m);

        Assert.Equal(95_000m, rule.Target(100_000m));    // 20 x 10,000 would be 200,000
    }

    [Fact]
    public void A_best_older_than_the_window_is_forgotten()
    {
        FloorRule rolling = new(4m, 0.90m, 0.95m, peakWindowDays: 1m);
        FloorRule forever = new(4m, 0.90m, 0.95m, peakWindowDays: 0m);
        foreach (FloorRule rule in new[] { rolling, forever })
        {
            rule.Update(0, 100_000m);
            rule.Update(2 * Day, 80_000m);
        }

        Assert.Equal(80_000m, rolling.Peak);
        Assert.Equal(72_000m, rolling.Floor);
        Assert.Equal(32_000m, rolling.Target(80_000m));
        Assert.Equal(100_000m, forever.Peak);
        Assert.Equal(0m, forever.Target(80_000m));
    }

    [Fact]
    public void The_window_is_inclusive_of_its_first_instant()
    {
        FloorRule rule = new(4m, 0.90m, 0.95m, peakWindowDays: 1m);
        rule.Update(0, 100_000m);
        rule.Update(Day, 80_000m);

        Assert.Equal(100_000m, rule.Peak);               // exactly one day old is still inside
    }

    [Fact]
    public void The_peak_matches_a_brute_force_maximum_over_the_window()
    {
        // An independent reference: scan every earlier value whose time is inside the window.
        Random random = new(11);
        FloorRule rule = new(4m, 0.90m, 0.95m, peakWindowDays: 0.5m);
        List<(long At, decimal Equity)> seen = [];
        long at = 0;
        for (int i = 0; i < 2_000; i++)
        {
            at += random.Next(1, 120) * 60_000_000_000L;
            decimal equity = 100_000m + random.Next(-20_000, 20_000);
            rule.Update(at, equity);
            seen.Add((at, equity));
            decimal expected = seen.Where(s => s.At >= at - (Day / 2)).Max(s => s.Equity);
            Assert.Equal(expected, rule.Peak);
        }
    }

    [Fact]
    public void The_floor_price_is_where_cash_plus_coin_equals_the_floor()
    {
        FloorRule rule = new(4m, 0.90m, 0.95m, 30m);
        rule.Update(0, 100_000m);

        // 40,000 of coin at 50,000 is 0.8 coin and 60,000 cash: (90,000 - 60,000) / 0.8 = 37,500, a 25 % fall,
        // which is 1 / multiplier, as the rule intends.
        Assert.Equal(37_500m, rule.FloorPrice(cash: 60_000m, coin: 0.8m));
        Assert.Null(rule.FloorPrice(cash: 95_000m, coin: 0.1m));   // the cash alone is above the floor
        Assert.Null(rule.FloorPrice(cash: 95_000m, coin: 0m));
    }

    [Fact]
    public void A_restored_rule_has_the_same_peak_and_floor()
    {
        FloorRule rule = new(4m, 0.90m, 0.95m, 1m);
        rule.Update(0, 100_000m);
        rule.Update(Day / 2, 98_000m);
        rule.Update(Day, 97_000m);

        FloorRule restored = new(4m, 0.90m, 0.95m, 1m);
        restored.Restore(rule.Snapshot());
        rule.Update(Day + (Day / 4), 96_000m);
        restored.Update(Day + (Day / 4), 96_000m);

        Assert.Equal(rule.Peak, restored.Peak);
        Assert.Equal(98_000m, restored.Peak);            // 100,000 left the window
    }

    [Theory]
    [InlineData(0, 0.9, 0.95)]
    [InlineData(4, 1.0, 0.95)]
    [InlineData(4, 0.9, 1.5)]
    public void Settings_that_cannot_describe_a_floor_are_refused(decimal multiplier, decimal floorFraction, decimal maxExposure) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new FloorRule(multiplier, floorFraction, maxExposure, 30m));
}
