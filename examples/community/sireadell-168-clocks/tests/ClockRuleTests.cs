namespace Sireadell.Clocks168.Tests;

// The rule on its own. Every expected value is worked out by hand in the comment beside it.
public sealed class ClockRuleTests
{
    private const int Week = ClockRule.Clocks;

    private static readonly long Monday = Slot(2025, 1, 6, 0);

    private static long Slot(int year, int month, int day, int hour) =>
        new DateTimeOffset(year, month, day, hour, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds() / 3_600;

    private static ClockRule All(int weeks = 1) => new(weeks, 1, 0, 0.20m);

    /// <summary>A price that wanders without a pattern a week long, the same on every machine.</summary>
    private static decimal Price(int i) => 1_000m + (i * 7_919 % 1_009);

    [Theory]
    [InlineData(1970, 1, 1, 0, 72)]     // the epoch was a Thursday: 3 days x 24
    [InlineData(2025, 1, 6, 0, 0)]      // Monday 00:00
    [InlineData(2025, 1, 5, 23, 167)]   // Sunday 23:00, the last hour of the week
    [InlineData(2024, 12, 31, 23, 47)]  // Tuesday 23:00: 24 + 23
    [InlineData(2025, 1, 1, 0, 48)]     // Wednesday 00:00, one hour later, across the year end
    [InlineData(2024, 2, 29, 12, 84)]   // leap day, a Thursday: 72 + 12
    [InlineData(2024, 3, 1, 0, 96)]     // the Friday after it: 4 x 24
    public void A_clock_is_the_hour_of_the_utc_week(int year, int month, int day, int hour, int expected)
    {
        Assert.Equal(expected, ClockRule.ClockOf(Slot(year, month, day, hour)));
    }

    [Theory]
    [InlineData(151, true)]    // over (100 + 200) / 2 = 150; an average that included it, (200 + 151) / 2, would say no
    [InlineData(150, false)]   // equal is not above
    [InlineData(149, false)]
    public void A_close_is_compared_with_the_weeks_before_it_and_not_with_itself(int close, bool expected)
    {
        ClockRule rule = All(weeks: 2);
        rule.Update(Monday, 100m, false);
        rule.Update(Monday + Week, 200m, false);
        Assert.False(rule.Vote(0));   // only one earlier week is known, and two are needed

        rule.Update(Monday + (2 * Week), close, false);

        Assert.Equal(expected, rule.Vote(0));
    }

    [Fact]
    public void The_oldest_week_leaves_the_average()
    {
        ClockRule rule = All(weeks: 2);
        rule.Update(Monday, 1_000m, false);
        rule.Update(Monday + Week, 100m, false);
        rule.Update(Monday + (2 * Week), 100m, false);

        // Against (100 + 100) / 2 = 100 this is a yes; with the first week still in, (1000 + 100 + 100) / 3 = 400, it is a no.
        rule.Update(Monday + (3 * Week), 101m, false);

        Assert.True(rule.Vote(0));
    }

    [Fact]
    public void Each_hour_moves_one_clock_and_the_weight_is_the_share_that_says_yes()
    {
        ClockRule rule = All();
        for (int i = 0; i < Week; i++)
        {
            rule.Update(Monday + i, 50m, false);
        }

        Assert.Equal(0, rule.Votes);
        for (int i = 0; i < 42; i++)
        {
            rule.Update(Monday + Week + i, 51m, false);
            Assert.Equal(i + 1, rule.Votes);
        }

        Assert.Equal(0.25m, rule.Weight);   // 42 of 168
    }

    [Fact]
    public void The_168_single_clocks_are_the_votes_inside_the_ensemble()
    {
        const int weeks = 3;
        const int hours = 9 * Week;
        ClockRule all = All(weeks);
        ClockRule[] alone = [.. Enumerable.Range(0, Week).Select(k => new ClockRule(weeks, Week, k, 0.20m))];
        for (int i = 0; i < hours; i++)
        {
            all.Update(Monday + i, Price(i), false);
            foreach (ClockRule rule in alone)
            {
                rule.Update(Monday + i, Price(i), false);
            }
        }

        int yes = 0;
        for (int k = 0; k < Week; k++)
        {
            // The same vote worked out from the price list alone: the last close of this hour against its three before it.
            int last = hours - Week + k;
            decimal average = (Price(last - Week) + Price(last - (2 * Week)) + Price(last - (3 * Week))) / weeks;
            bool expected = Price(last) > average;
            yes += expected ? 1 : 0;

            Assert.Equal(expected, all.Vote(k));
            Assert.Equal(expected ? 1m : 0m, alone[k].Weight);
        }

        Assert.InRange(yes, 1, Week - 1);   // the prices do split the clocks, so the comparison says something
        Assert.Equal(yes, all.Votes);
    }

    [Fact]
    public void The_even_and_the_odd_team_share_out_the_ensemble()
    {
        ClockRule all = All();
        ClockRule even = new(1, 2, 0, 0.20m);
        ClockRule odd = new(1, 2, 1, 0.20m);
        for (int i = 0; i < 3 * Week; i++)
        {
            foreach (ClockRule rule in new[] { all, even, odd })
            {
                rule.Update(Monday + i, Price(i), false);
            }
        }

        Assert.Equal(84, even.Members);
        Assert.Equal(84, odd.Members);
        Assert.Equal(all.Votes, even.Votes + odd.Votes);
    }

    [Fact]
    public void One_missed_week_keeps_the_vote_and_two_clear_it()
    {
        ClockRule rule = All();
        rule.Update(Monday, 100m, false);
        long yes = Monday + Week;
        rule.Update(yes, 110m, false);
        Assert.True(rule.Vote(0));

        // Clock 0 misses its next candle, a week later. At 335 hours it still says what it said.
        rule.Update(yes + (2 * Week) - 1, 110m, false);
        Assert.True(rule.Vote(0));

        // It misses the one after that as well: 337 hours after its last candle it has nothing current to say.
        rule.Update(yes + (2 * Week) + 1, 110m, false);
        Assert.False(rule.Vote(0));
    }

    [Fact]
    public void The_stop_follows_the_best_close_of_the_last_168_hours()
    {
        ClockRule rule = All();
        rule.Update(Monday, 100m, true);
        rule.Update(Monday + 1, 90m, true);
        Assert.Equal(80m, rule.StopLevel);   // 0.8 x 100

        rule.Update(Monday + 167, 85m, true);
        Assert.Equal(100m, rule.High);       // 167 hours old: still inside

        rule.Update(Monday + 168, 85m, true);
        Assert.Equal(90m, rule.High);        // 168 hours old: gone, and the next best is 90
        Assert.Equal(72m, rule.StopLevel);
    }

    [Fact]
    public void With_nothing_held_the_stop_starts_again_from_the_present_close()
    {
        ClockRule rule = All();
        rule.Update(Monday, 100m, true);

        rule.Update(Monday + 1, 70m, false);
        Assert.Equal(56m, rule.StopLevel);   // 0.8 x 70, not 0.8 x 100: a purchase at 70 is not already under its stop

        rule.Update(Monday + 2, 65m, true);
        Assert.Equal(70m, rule.High);
    }

    [Fact]
    public void After_a_stop_the_votes_come_back_one_an_hour()
    {
        ClockRule rule = All();
        for (int i = 0; i < Week; i++)
        {
            rule.Update(Monday + i, 50m, false);
        }

        for (int i = 0; i < 100; i++)
        {
            rule.Update(Monday + Week + i, 51m, true);
        }

        Assert.Equal(100, rule.Votes);
        rule.StopHit();
        Assert.Equal(0, rule.Votes);
        for (int i = 0; i < 10; i++)
        {
            rule.Update(Monday + Week + 100 + i, 51m, true);
            Assert.Equal(i + 1, rule.Votes);
        }
    }

    [Fact]
    public void A_candle_seen_twice_changes_nothing()
    {
        ClockRule rule = All();
        Assert.True(rule.Update(Monday, 100m, false));
        string before = rule.Snapshot();

        Assert.False(rule.Update(Monday, 200m, false));
        Assert.False(rule.Update(Monday - 1, 200m, false));

        Assert.Equal(before, rule.Snapshot());
    }

    [Fact]
    public void Saved_and_restored_it_goes_on_as_if_never_stopped()
    {
        ClockRule unbroken = All(weeks: 2);
        ClockRule first = All(weeks: 2);
        for (int i = 0; i < 700; i++)
        {
            unbroken.Update(Monday + i, Price(i), i % 300 > 20);
            first.Update(Monday + i, Price(i), i % 300 > 20);
        }

        ClockRule second = All(weeks: 2);
        second.Restore(first.Snapshot());
        for (int i = 700; i < 1_400; i++)
        {
            unbroken.Update(Monday + i, Price(i), true);
            second.Update(Monday + i, Price(i), true);
            Assert.Equal(unbroken.Votes, second.Votes);
            Assert.Equal(unbroken.StopLevel, second.StopLevel);
        }

        Assert.Equal(unbroken.Snapshot(), second.Snapshot());
    }

    [Theory]
    [InlineData(0, 1, 0)]       // no weeks
    [InlineData(10, 5, 0)]      // 168 clocks do not divide into 5 equal teams
    [InlineData(10, 168, 168)]  // the last clock is 167
    [InlineData(10, 2, -1)]
    public void Settings_that_mean_nothing_are_refused(int weeks, int teams, int team)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ClockRule(weeks, teams, team, 0.20m));
    }
}
