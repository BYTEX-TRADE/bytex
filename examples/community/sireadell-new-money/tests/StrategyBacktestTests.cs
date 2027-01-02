using Bytex.Backtest;
using Bytex.Core.Model;

namespace Sireadell.NewMoney.Tests;

/// <summary>The strategy in the real Engine, over made-up prices.</summary>
public sealed class StrategyBacktestTests
{
    private const int Days = 150;

    private static int Sunday(int from) => Enumerable.Range(from, 7).Single(Market.IsSunday);

    [Theory]
    [InlineData(Mode.Rule)]
    [InlineData(Mode.Tired)]
    [InlineData(Mode.Any)]
    public void Every_mode_trades_both_ways_on_Binance_only_and_no_order_is_refused(Mode mode)
    {
        BacktestResult result = Market.Run(Market.Data(Market.Wander(Days, 1), 0.0001m), mode);
        Assert.Contains(result.Fills, f => f.Side == OrderSide.Buy);
        Assert.Contains(result.Fills, f => f.Side == OrderSide.Sell);
        Assert.DoesNotContain(result.Orders, o => o.Status is OrderStatus.Denied or OrderStatus.Rejected);
        Assert.All(result.Fills, f => Assert.Equal(Market.Binance, f.MarketKey.Venue));
    }

    [Fact]
    public void Orders_follow_a_Sunday_and_fill_at_the_open_of_Monday()
    {
        Market.Row[] rows = Market.Wander(Days, 2);
        BacktestResult result = Market.Run(Market.Data(rows));
        Assert.NotEmpty(result.Fills);
        foreach (var fill in result.Fills)
        {
            // The fill carries the end of Monday's first candle, 08:00.
            int day = Enumerable.Range(0, Days).Single(d => Market.Midnight(d) - (16 * Market.Hour) == fill.EventTime.Value);
            int coin = Array.FindIndex(Market.Codes, c => Market.Perp(c) == fill.MarketKey);
            Assert.True(Market.IsSunday(day - 1));
            Assert.True(Market.First.AddDays(day) > new DateOnly(2022, 1, 1));
            Assert.Equal(Market.Step(rows, coin, day, 0), fill.LastPx.Value);
        }
    }

    [Fact]
    public void The_first_orders_hold_a_quarter_of_the_account_in_each_coin_the_sum_points_to()
    {
        // The first Sunday of trading is 2 January 2022, and 5 December is four weeks before.
        Market.Row[] rows = Market.Wander(Days, 3);
        int now = Sunday(28);
        Market.Row a = rows[now - 28];
        Market.Row b = rows[now];
        BacktestResult result = Market.Run(Market.Data(rows));
        for (int i = 0; i < Market.Codes.Length; i++)
        {
            int direction = b.Open[i] > a.Open[i] ? Math.Sign(b.Close[i] - a.Close[i]) : 0;
            var fills = result.Fills.Where(f => f.MarketKey == Market.Perp(Market.Codes[i]) && f.EventTime.Value == Market.Midnight(now) + (8 * Market.Hour)).ToArray();
            decimal value = fills.Sum(f => (f.Side == OrderSide.Buy ? 1m : -1m) * f.LastQty.Value * f.LastPx.Value);
            Assert.InRange(value, (direction * 24_500m) - 20m, (direction * 24_500m) + 20m);
        }

        Assert.NotEmpty(result.Fills);
        Assert.Equal(Market.Midnight(now) + (8 * Market.Hour), result.Fills[0].EventTime.Value);
    }

    [Fact]
    public void Funding_moves_money_from_longs_to_shorts_at_eight_in_the_morning_already()
    {
        using BacktestEngine engine = Market.Engine(Market.Strategy(), Market.Data(Market.Wander(75, 4), 0.01m));
        engine.Run();
        BacktestResult result = engine.GetResult();
        var payments = result.Funding.ToArray();
        Assert.NotEmpty(payments);
        Assert.Equal(result.Fills[0].EventTime.Value + (Market.Hour / 3600), payments[0].Timestamp.Value);
        Assert.All(payments, p => Assert.Equal(p.Quantity > 0m, p.Amount < 0m));
    }

    [Fact]
    public void Changing_later_days_changes_no_earlier_fill()
    {
        const int cut = Days - 30;
        Market.Row[] rows = Market.Wander(Days, 5);
        Market.Row[] other = [.. rows[..cut], .. Market.Wander(30, 99)];
        string first = Market.Print(Market.Run(Market.Data(rows)), Market.Midnight(cut - 1));
        Assert.NotEmpty(first);
        Assert.Equal(first, Market.Print(Market.Run(Market.Data(other)), Market.Midnight(cut - 1)));
    }

    [Fact]
    public void A_missing_count_moves_the_orders_by_one_candle_and_only_that_coin_keeps_its_position()
    {
        Market.Row[] rows = Market.Wander(Days, 6);
        int sunday = Sunday(70);
        string coin = Market.Codes[1];
        BacktestResult whole = Market.Run(Market.Data(rows));
        BacktestResult result = Market.Run(Market.Data(rows, missing: (i, day) => i == 1 && day == sunday));
        Assert.Equal(Market.Print(whole, Market.Midnight(sunday)), Market.Print(result, Market.Midnight(sunday)));
        Assert.DoesNotContain(result.Fills, f => f.EventTime.Value == Market.Midnight(sunday) + (8 * Market.Hour));
        var late = result.Fills.Where(f => f.EventTime.Value == Market.Midnight(sunday) + (16 * Market.Hour)).ToArray();
        Assert.NotEmpty(late);

        // What the other coins got then is what they get without the gap, one candle later.
        var usual = whole.Fills.Where(f => f.EventTime.Value == Market.Midnight(sunday) + (8 * Market.Hour) && f.MarketKey != Market.Perp(coin));
        Assert.Equal(usual.Select(f => (f.MarketKey, f.Side)), late.Where(f => f.MarketKey != Market.Perp(coin)).Select(f => (f.MarketKey, f.Side)));
    }

    [Fact]
    public void Two_runs_are_the_same()
    {
        Market.Row[] rows = Market.Wander(Days, 7);
        string first = Market.Print(Market.Run(Market.Data(rows, 0.0001m)));
        Assert.NotEmpty(first);
        Assert.Equal(first, Market.Print(Market.Run(Market.Data(rows, 0.0001m))));
    }

    [Fact]
    public void A_saved_strategy_goes_on_with_the_same_weeks_and_target()
    {
        Market.Row[] rows = Market.Wander(Days, 8);
        NewMoneyStrategy before = Market.Strategy();
        using BacktestEngine first = Market.Engine(before, Market.Data(rows));
        first.Run();
        NewMoneyStrategy after = Market.Strategy();
        using BacktestEngine second = Market.Engine(after, Market.Data(rows, from: Days - 1));
        second.Cache.SaveRuntimeModuleState(after.RuntimeModuleId, before.Save());
        after.Load();
        Assert.Contains(before.Target, t => t != 0);
        Assert.Equal(before.Target, after.Target);
        Assert.Equal(before.Save().Values.Single(), after.Save().Values.Single());
    }

    [Fact]
    public void Settings_that_make_no_sense_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new NewMoneyStrategy(new NewMoneyConfig { Coins = [] }));
        Assert.Throws<ArgumentException>(() => new NewMoneyStrategy(new NewMoneyConfig { Coins = ["ETH", "ETH"] }));
        Assert.Throws<ArgumentException>(() => new NewMoneyStrategy(new NewMoneyConfig { Coins = ["ETH"], Band = 1 }));
    }
}
