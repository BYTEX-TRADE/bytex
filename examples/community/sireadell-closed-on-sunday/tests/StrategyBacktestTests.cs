using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Sireadell.ClosedOnSunday.Tool;

namespace Sireadell.ClosedOnSunday.Tests;

/// <summary>End to end through the Engine's own backtest. Every run is also compared with the replay.</summary>
public sealed class StrategyBacktestTests
{
    private const int Hours = 200;

    /// <summary>Friday 1.25. On Saturday the price goes to one value and on Monday 02:00 to another.</summary>
    private static List<HourCandle> Week(decimal weekend, decimal monday) => Run.Road(Hours, 1.25m, (130, weekend), (170, monday));

    [Theory]
    [InlineData("1.20", "1.24", Run.Sunday, "1.20", "83.33")]   // cheaper: Sunday
    [InlineData("1.28", "1.26", Run.Monday, "1.26", "79.36")]   // dearer: Monday
    [InlineData("1.25", "1.30", Run.Monday, "1.30", "76.92")]   // the same: Monday, which was the worse day here
    public void One_week_by_hand(string weekend, string monday, int sent, string price, string coins)
    {
        static decimal D(string text) => decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        List<HourCandle>[] candles = [Week(D(weekend), D(monday))];
        (Arm arm, BacktestResult result) = Run.InEngine(candles);
        Assert.Equal([(sent, sent + 1, D(price), D(coins))], arm.Hours());
        Assert.Equal(decimal.Round(D(price) * D(coins) * 0.001m, 8), result.Fills.Single().Commission.Amount);
        Same(arm, candles);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.001)]
    [InlineData(0.05)]
    public void The_gain_does_not_depend_on_the_fee(double fee)
    {
        List<HourCandle>[] candles = [Run.Data(30, 3)];
        decimal[] Gains(decimal rate)
        {
            Dictionary<string, Tape> tapes = Run.Tapes(candles);
            Arm Of(Pick pick) => Run.InEngine(candles, Run.Config(1) with { Pick = pick }, rate).Arm;
            return [.. Purchase.Of(Of(Pick.Rule), tapes, Of(Pick.Sunday), Of(Pick.Monday)).Select(p => p.AgainstSplit)];
        }

        decimal[] gains = Gains((decimal)fee);
        Assert.Equal(30, gains.Length);
        Assert.Equal(Gains(0.001m), gains);
    }

    [Fact]
    public void Both_clock_changes_of_new_york_and_london_leave_the_hours_as_they_are()
    {
        // 2018 from January to December: 11 and 25 March, 28 October and 4 November are among its Sundays.
        List<HourCandle>[] candles = [Run.Data(50, 8)];
        (Arm arm, _) = Run.InEngine(candles);
        Dictionary<DateTime, DateTime> bought = Purchase.Weeks(arm, "EURUSDT").ToDictionary(w => Tool.Markets.Time(w.Key), w => Tool.Markets.Time(w.Value.Single().Sent));
        Assert.Equal(50, bought.Count);
        Assert.All(bought.Values, t => Assert.Contains((t.DayOfWeek, t.Hour), new[] { (DayOfWeek.Sunday, 21), (DayOfWeek.Monday, 9) }));
        foreach ((int month, int day) in new[] { (3, 11), (3, 25), (10, 28), (11, 4) })
        {
            DateTime sunday = new(2018, month, day, 0, 0, 0, DateTimeKind.Utc);
            Assert.Contains(bought[sunday.AddDays(-2).AddHours(21)], new[] { sunday.AddHours(21), sunday.AddDays(1).AddHours(9) });
        }

        Same(arm, candles);
    }

    [Fact]
    public void A_holiday_at_home_changes_nothing()
    {
        // Good Friday and Easter Monday 2018 were 30 March and 2 April. Nobody at home trades, the pair here does not move.
        const int good = (12 * 168) + Run.Friday;
        Assert.True(Season.Holiday(Run.At(good)));
        List<HourCandle>[] candles = [Run.Road((14 * 168) + 20, 1.25m, (good - 30, 1.24m), (good + 90, 1.27m))];
        (Arm arm, _) = Run.InEngine(candles);
        Assert.Equal((good + 60L, 1.24m), arm.Hours().Where(f => f.Sent > good).Select(f => (f.Sent, f.Price)).First());
        Same(arm, candles);
    }

    [Theory]
    [InlineData(Run.Friday - 1)]
    [InlineData(Run.Look - 1)]
    public void Without_one_of_the_two_prices_it_waits_for_monday(int hour)
    {
        // It is cheaper on Sunday, so with both prices it would buy then. Once the candle is absent, once nothing traded in it.
        foreach (List<HourCandle> candles in new[] { Week(1.20m, 1.24m).Without(hour, hour + 1), Week(1.20m, 1.24m).Volume(hour, hour + 1, 0m) })
        {
            (Arm arm, _) = Run.InEngine([candles]);
            Assert.Equal([(Run.Monday, Run.Monday + 1, 1.24m, 80.64m)], arm.Hours());
            Same(arm, [candles]);
        }
    }

    [Theory]
    [InlineData(158, 163, Run.Sunday, 166)]              // over before the price is read: nothing is different
    [InlineData(160, 168, Run.Monday, 178)]              // the Sunday price is missing: Monday
    [InlineData(Run.Sunday, 169, Run.Sunday, 170)]       // begins when the order has gone out: filled at the first price after it
    public void Maintenance_on_sunday(int from, int to, int sent, int end)
    {
        List<HourCandle>[] candles = [Week(1.20m, 1.24m).Without(from, to)];
        (Arm arm, _) = Run.InEngine(candles);
        Assert.Equal([((long)sent, (long)end)], arm.Hours().Select(f => (f.Sent, f.End)));
        Same(arm, candles);
    }

    [Theory]
    [InlineData(172, 182, 183, 184)]                     // from Monday 04:00 to 14:00: sent once the first candle after it is in
    [InlineData(Run.Monday, 180, Run.Monday, 181)]
    public void Maintenance_on_monday(int from, int to, int sent, int end)
    {
        List<HourCandle>[] candles = [Week(1.28m, 1.26m).Without(from, to)];
        (Arm arm, _) = Run.InEngine(candles);
        Assert.Equal([((long)sent, (long)end)], arm.Hours().Select(f => (f.Sent, f.End)));
        Same(arm, candles);
    }

    [Fact]
    public void What_a_thin_hour_does_not_fill_goes_to_the_next_ones()
    {
        // A tenth of 300 coins can be had each hour: 30 at 1.20, again 30 at 1.20, then 22.58 at 1.24 for the last 28 dollars.
        List<HourCandle>[] candles = [Run.Road(Hours, 1.25m, (130, 1.20m), (Run.Sunday + 2, 1.24m)).Volume(Run.Sunday, Hours, 300m)];
        (Arm arm, BacktestResult result) = Run.InEngine(candles);
        Assert.Equal([(165L, 30m, 1.20m), (166L, 30m, 1.20m), (167L, 22.58m, 1.24m)], arm.Hours().Select(f => (f.Sent, f.Coins, f.Price)));
        Assert.InRange(result.Fills.Sum(f => f.LastQty.Value * f.LastPx.Value), 95m, 100m);
        Same(arm, candles);
    }

    [Fact]
    public void What_a_whole_week_cannot_fill_is_given_up_on_friday()
    {
        // Half a coin an hour from Sunday 21:00. After 120 hours the next week begins and the old amount is dropped.
        List<HourCandle>[] candles = [Run.Road(2 * 168, 1.25m, (130, 1.20m)).Volume(Run.Sunday, 2 * 168, 5m)];
        (Arm arm, _) = Run.InEngine(candles);
        Assert.Equal(120, arm.Hours().Length);
        Assert.Equal(Run.Friday + 168, arm.Hours()[^1].End);
        Assert.Equal(60m, arm.Hours().Sum(f => f.Coins));
        Assert.Equal(arm.Hours().Select(f => f.Sent), Replay.Week(Run.Tapes(candles)["EURUSDT"], Run.At(Run.Friday), null, 100m).Select(f => f.Sent - Sample.Start));
    }

    [Fact]
    public void A_market_that_ends_gets_no_more_orders_and_the_others_go_on()
    {
        List<HourCandle> ends = Run.Data(6, 1);
        List<HourCandle>[] candles = [ends, Run.Data(12, 2)];
        (Arm arm, BacktestResult result) = Run.InEngine(candles);
        Assert.Equal(6, arm.Hours("EURUSDT").Length);
        Assert.Equal(12, arm.Hours("PAXGUSDT").Length);
        Assert.Equal(18, result.Orders.Count);
        Same(arm, candles);
    }

    [Fact]
    public void A_market_that_begins_in_midweek_waits_for_its_first_friday()
    {
        // Its first candle is on Tuesday of the third week. The week that began on the Friday before is not its own.
        List<HourCandle>[] candles = [Run.Data(6, 1), [.. Run.Data(6, 2).Skip((2 * 168) + 30)]];
        (Arm arm, _) = Run.InEngine(candles);
        Assert.Equal(6, arm.Hours("EURUSDT").Length);
        Assert.Equal(4, arm.Hours("PAXGUSDT").Length);
        Assert.True(arm.Hours("PAXGUSDT")[0].Sent >= (2 * 168) + Run.Sunday);
        Same(arm, candles);
    }

    [Fact]
    public void Four_markets_share_one_account_in_three_currencies()
    {
        List<HourCandle>[] candles = [.. Enumerable.Range(1, 4).Select(seed => Run.Data(20, seed))];
        ClosedOnSundayConfig config = Run.Config(4) with { Amounts = [100m, 100m, 1_000m, 50m] };
        using BacktestEngine engine = Run.Engine(candles, new ClosedOnSundayStrategy(config));
        engine.Run();
        BacktestResult result = engine.GetResult();
        Arm arm = Run.Saved(config, result);
        Same(arm, candles);

        var account = engine.Cache.Accounts().Single();
        decimal Left(params string[] markets) => 100_000m - result.Fills.Where(f => markets.Contains(f.MarketKey.Symbol.Value)).Sum(f => (f.LastQty.Value * f.LastPx.Value) + f.Commission.Amount);
        Assert.Equal(Left("EURUSDT", "PAXGUSDT") + arm.Orders.Where(o => o.Market.StartsWith("USDT", StringComparison.Ordinal)).Sum(o => o.Coins), account.BalanceTotal(Currencies.USDT)!.Value.Amount, 6);
        Assert.Equal(Left("USDTTRY"), account.BalanceTotal(Currencies.TRY)!.Value.Amount, 0);
        Assert.Equal(Left("USDTBRL"), account.BalanceTotal(Currencies.BRL)!.Value.Amount, 0);
        Assert.Equal(arm.Orders.Where(o => o.Market == "PAXGUSDT").Sum(o => o.Coins), account.BalanceTotal(Currency.FromCode("PAXG"))!.Value.Amount);
        Assert.All(result.Fills, f => Assert.Equal(OrderSide.Buy, f.Side));
    }

    [Theory]
    [InlineData(Pick.Rule, 0, 0)]
    [InlineData(Pick.Sunday, 0, 0)]
    [InlineData(Pick.Monday, 0, 0)]
    [InlineData(Pick.Rule, 3, 0)]
    [InlineData(Pick.Rule, 6, 0)]
    [InlineData(Pick.Rule, 0, 1)]
    public void The_replay_buys_the_same_in_markets_with_holes(Pick pick, int shift, int delay)
    {
        for (int seed = 1; seed <= 4; seed++)
        {
            // One candle in nine is missing or empty, and volume runs from nothing to plenty.
            Random random = new(seed);
            List<HourCandle>[] candles = [[.. Run.Data(60, seed).Where(_ => random.Next(18) > 0).Select(c => c with { Volume = random.Next(18) == 0 ? 0m : random.Next(3) == 0 ? random.Next(1, 400) : 100_000m })]];
            (Arm arm, _) = Run.InEngine(candles, Run.Config(1) with { Pick = pick, ShiftDays = shift, DelayHours = delay });
            Same(arm, candles);
        }
    }

    [Fact]
    public void Two_runs_are_the_same()
    {
        List<HourCandle>[] candles = [Run.Data(40, 1), Run.Data(40, 2)];
        Arm first = Run.InEngine(candles).Arm;
        Assert.Equal(80, first.Orders.Count);
        Assert.Equal(first.Orders, Run.InEngine(candles).Arm.Orders);
    }

    [Theory]
    [InlineData((3 * 168) + 120)]   // on Saturday, with Friday's price known
    [InlineData((3 * 168) + 160)]   // on Sunday 16:00
    [InlineData((4 * 168) + 5)]     // on Monday 05:00, decided or still due
    [InlineData((4 * 168) + 50)]    // on Wednesday, with nothing to do
    public void A_restart_buys_as_the_unbroken_run_does(int stop)
    {
        List<HourCandle>[] candles = [Run.Data(8, 5), Run.Data(8, 6)];
        Assert.Equal(Run.InEngine(candles).Arm.Orders, Restarted(candles, stop).Orders);
    }

    [Fact]
    public void A_restart_over_the_sunday_price_waits_for_monday()
    {
        // Stopped before 20:00 is read and back after it. The price counts as missing, and the week still has one purchase.
        List<HourCandle>[] candles = [Week(1.20m, 1.24m)];
        Assert.Equal([(Run.Monday, 1.24m)], Restarted(candles, Run.Look).Hours().Select(f => ((int)f.Sent, f.Price)));
    }

    private static Arm Restarted(List<HourCandle>[] candles, int stop)
    {
        ClosedOnSundayConfig config = Run.Config(candles.Length);
        ClosedOnSundayStrategy before = new(config), after = new(config);
        using BacktestEngine first = Run.Engine([.. candles.Select(c => c[..stop])], before);
        first.Run();
        using BacktestEngine second = Run.Engine([.. candles.Select(c => c[stop..])], after);
        second.Cache.SaveRuntimeModuleState(after.RuntimeModuleId, before.Save());
        after.Load();
        second.Run();
        return Run.Saved(config, first.GetResult(), second.GetResult());
    }

    [Fact]
    public void Settings_that_make_no_sense_are_refused()
    {
        ClosedOnSundayConfig good = Run.Config(2);
        foreach (ClosedOnSundayConfig bad in new[]
        {
            good with { Markets = [], Amounts = [] },
            good with { Markets = ["EURUSDT", "EURUSDT"] },
            good with { Amounts = [100m] },
            good with { Amounts = [100m, 0m] },
            good with { ShiftDays = 7 },
            good with { DelayHours = 12 },
            good with { MinShare = 0m },
        })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new ClosedOnSundayStrategy(bad));
        }
    }

    private static void Same(Arm arm, List<HourCandle>[] candles) => Assert.True(Check.Verify(arm, Run.Tapes(candles)));
}
