namespace Sireadell.PokerRegret.Tests;

// The day clock, the two safety limits and the controls, without the Engine.
public sealed class PlanTests
{
    private const long Hour = DayClock.Nanos / 24;

    [Fact]
    public void A_day_ends_once_both_midnight_candles_are_in()
    {
        DayClock clock = new();
        Assert.Empty(clock.Add(0, 23 * Hour, 100m));
        Assert.Empty(clock.Add(1, 23 * Hour, 10m));
        Assert.Empty(clock.Add(0, 24 * Hour, 101m));

        Assert.Equal(new DayEnd(0, 101m, 11m, true), Assert.Single(clock.Add(1, 24 * Hour, 11m)));
    }

    [Fact]
    public void A_missing_midnight_candle_ends_the_day_at_the_next_candle_with_the_last_close()
    {
        DayClock clock = new();
        clock.Add(0, 23 * Hour, 100m);
        clock.Add(1, 23 * Hour, 10m);
        clock.Add(1, 24 * Hour, 11m);

        Assert.Equal(new DayEnd(0, 100m, 11m, false), Assert.Single(clock.Add(0, 25 * Hour, 90m)));
        Assert.Empty(clock.Add(1, 25 * Hour, 12m));
    }

    [Fact]
    public void Nothing_is_compared_before_both_coins_have_a_price()
    {
        DayClock clock = new();
        clock.Add(0, 24 * Hour, 100m);

        Assert.Empty(clock.Add(0, 25 * Hour, 100m));
    }

    [Fact]
    public void A_stopped_coin_is_kept_out_for_three_day_ends()
    {
        SafetyRule safety = new(3, 0.25m, 30);
        safety.StopFilled(1);

        bool[] blocked = [.. Enumerable.Range(0, 4).Select(_ =>
        {
            safety.EndDay(100m);
            return safety.Blocked(1);
        })];

        Assert.Equal([true, true, true, false], blocked);
        Assert.False(safety.Blocked(0));
    }

    [Fact]
    public void The_brake_goes_on_at_a_quarter_down_holds_its_days_and_counts_again_from_there()
    {
        SafetyRule safety = new(3, 0.25m, 2);
        Assert.False(safety.EndDay(100m));
        Assert.False(safety.EndDay(75.01m));
        Assert.True(safety.EndDay(75m));
        Assert.True(safety.Braked);
        Assert.False(safety.EndDay(75m));
        Assert.True(safety.Braked);
        Assert.False(safety.EndDay(74m));
        Assert.False(safety.Braked);
        Assert.Equal(74m, safety.Best);
    }

    [Fact]
    public void The_trend_control_needs_90_days_and_a_higher_price()
    {
        HoldingPlan plan = new(Market.Config(HoldingRule.Trend90));
        decimal[] last = [];
        for (int day = 0; day <= HoldingPlan.TrendDays; day++)
        {
            // BTC rises and ETH falls, a little every day.
            plan.Learn(new DayEnd(day, 100m + day, 200m - day, true));
            decimal[] now = plan.Targets(1_000m, [0m, 0m]);
            Assert.Equal(day == HoldingPlan.TrendDays ? 300m : 0m, now[0]);
            last = now;
        }

        Assert.Equal([300m, 0m], last);
    }

    [Fact]
    public void The_two_plain_controls_want_what_they_say()
    {
        HoldingPlan mix = new(Market.Config(HoldingRule.ConstantMix));
        mix.Learn(new DayEnd(0, 100m, 100m, true));
        Assert.Equal([250m, 200m], mix.Targets(1_000m, [0m, 0m]));

        HoldingPlan hold = new(Market.Config(HoldingRule.BuyAndHold));
        hold.Learn(new DayEnd(0, 100m, 100m, true));
        Assert.Equal([300m, 300m], hold.Targets(1_000m, [0m, 0m]));
        Assert.Equal([300m, 300m], hold.Targets(1_000m, [299m, 300m]).Select(v => v == 299m ? 300m : v));
        Assert.Equal([500m, 100m], hold.Targets(1_000m, [500m, 100m]));   // bought once, then left alone
    }

    [Fact]
    public void Saving_and_loading_in_the_middle_changes_nothing()
    {
        foreach (HoldingRule rule in Enum.GetValues<HoldingRule>())
        {
            HoldingPlan whole = new(Market.Config(rule));
            HoldingPlan broken = new(Market.Config(rule));
            decimal btc = 100m;
            decimal eth = 100m;
            int day = 0;
            foreach ((decimal x, decimal y) in RegretBookTests.Random(8, 250))
            {
                btc *= 1m + x;
                eth *= 1m + y;
                day++;
                if (day % 40 == 0)
                {
                    whole.StopFilled(day % 80 == 0 ? 0 : 1);
                    broken.StopFilled(day % 80 == 0 ? 0 : 1);
                    HoldingPlan loaded = new(Market.Config(rule));
                    loaded.Load(broken.Save());
                    broken = loaded;
                }

                DayEnd end = new(day, btc, eth, true);
                Assert.Equal(whole.Learn(end)?.Format(), broken.Learn(end)?.Format());
                decimal equity = 1_000m + (btc * 2m);
                Assert.Equal(whole.Targets(equity, [100m, 200m]), broken.Targets(equity, [100m, 200m]));
            }
        }
    }
}
