namespace Sireadell.FastKnock.Tests;

public sealed class KnockRuleTests
{
    private const long Minute = 60_000_000_000L;

    [Theory]
    [InlineData(0.5, 655, true)]
    [InlineData(0.5, 657, false)]
    [InlineData(1.0, 2_623, true)]
    [InlineData(1.0, 2_625, false)]
    public void The_limit_is_seven_days_times_the_gap_squared_over_the_1_in_20_point(double gap, long minutes, bool fast)
    {
        // 10,080 minutes x 0.25 / 3.8415 = 655.99; with a gap of 1 it is four times that, 2,623.98.
        Assert.Equal(fast, KnockRule.IsFast(minutes * Minute, (decimal)gap, 3.8415m));
    }

    [Fact]
    public void Two_steps_in_one_candle_are_fast() => Assert.True(KnockRule.IsFast(0, 0.5m, 3.8415m));

    [Theory]
    [InlineData(4, 2)]
    [InlineData(0.0004, 0.02)]
    [InlineData(1_000_000, 1_000)]
    public void The_root_is_right_to_twelve_places(double value, double root) =>
        Assert.InRange(KnockRule.Root((decimal)value) - (decimal)root, -0.000000000001m, 0.000000000001m);

    [Fact]
    public void The_weekly_move_is_the_root_of_168_times_the_mean_squared_hourly_change()
    {
        // Changes of +10 % and -10 %: mean square 0.01, so the root of 1.68.
        List<(long, decimal)> hours = [(Hour(0), 100m), (Hour(1), 110m), (Hour(2), 99m)];

        Assert.Equal(KnockRule.Root(1.68m), KnockRule.WeeklyMove(hours, Hour(2), 10, 2));
    }

    [Fact]
    public void A_missing_hour_is_not_measured_and_too_few_hours_give_nothing()
    {
        // The jump from hour 1 to hour 3 is not an hourly change.
        List<(long, decimal)> hours = [(Hour(0), 100m), (Hour(1), 110m), (Hour(3), 500m), (Hour(4), 450m)];

        Assert.Equal(KnockRule.Root(1.68m), KnockRule.WeeklyMove(hours, Hour(4), 10, 2));
        Assert.Null(KnockRule.WeeklyMove(hours, Hour(4), 10, 3));
    }

    [Fact]
    public void Only_the_window_is_measured()
    {
        List<(long, decimal)> hours = [(Hour(0), 1m), (Hour(1), 100m), (Hour(2), 110m), (Hour(3), 99m)];

        Assert.Equal(KnockRule.Root(1.68m), KnockRule.WeeklyMove(hours, Hour(3), 2, 2));
    }

    [Fact]
    public void Draws_depend_on_seed_coin_ladder_and_step_only()
    {
        decimal one = KnockRule.Draw(1, "BTCUSDT", 7, 0);

        Assert.Equal(one, KnockRule.Draw(1, "BTCUSDT", 7, 0));
        Assert.Equal(5, new HashSet<decimal> { one, KnockRule.Draw(2, "BTCUSDT", 7, 0), KnockRule.Draw(1, "ETHUSDT", 7, 0), KnockRule.Draw(1, "BTCUSDT", 8, 0), KnockRule.Draw(1, "BTCUSDT", 7, 1) }.Count);
        double mean = Enumerable.Range(0, 20_000).Average(i => (double)KnockRule.Draw(3, "XRPUSDT", i, 2));
        Assert.InRange(mean, 0.49, 0.51);
    }

    [Fact]
    public void A_steady_trendless_price_makes_a_little_under_one_ladder_in_twenty_too_fast()
    {
        // The formula watches the price all the time. Seen every 15 minutes, a few touches are missed, so the share is
        // under 5 %. The textbook correction for that puts it near 3.9 %; 40,000 ladders give an error of 0.1 %.
        Random random = new(20_261_224);
        const int ladders = 40_000;
        double step = 1.0 / Math.Sqrt(672);
        int fast = 0;
        for (int i = 0; i < ladders; i++)
        {
            double price = 0;
            for (int quarter = 1; KnockRule.IsFast(quarter * 15 * Minute, 0.5m, 3.8415m); quarter++)
            {
                price += step * Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
                if (price <= -0.5)
                {
                    fast++;
                    break;
                }
            }
        }

        Assert.InRange(fast / (double)ladders, 0.036, 0.042);
    }

    private static long Hour(int number) => number * KnockRule.HourNanos;
}
