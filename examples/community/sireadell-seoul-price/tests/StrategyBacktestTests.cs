using Bytex.Backtest;
using Bytex.Core.Model;

namespace Sireadell.SeoulPrice.Tests;

/// <summary>The strategy in the real Engine, over made-up prices.</summary>
public sealed class StrategyBacktestTests
{
    private const int Coins = 6;
    private const int Days = 130;

    [Theory]
    [InlineData(Mode.Rule)]
    [InlineData(Mode.Follow)]
    [InlineData(Mode.Price)]
    public void Every_mode_trades_on_Binance_only_and_no_order_is_refused(Mode mode)
    {
        BacktestResult result = Market.Run(Market.Data(Market.Wander(Coins, Days, 1), 0.0001m), Coins, mode);
        Assert.NotEmpty(result.Fills);
        Assert.DoesNotContain(result.Orders, o => o.Status is OrderStatus.Denied or OrderStatus.Rejected);
        Assert.All(result.Fills, f => Assert.Equal(Market.Binance, f.MarketKey.Venue));
    }

    [Fact]
    public void Orders_follow_a_Sunday_and_fill_at_the_open_of_Monday()
    {
        Closes[] rows = Market.Wander(Coins, Days, 2);
        BacktestResult result = Market.Run(Market.Data(rows), Coins);
        Assert.NotEmpty(result.Fills);
        foreach (var fill in result.Fills)
        {
            // The fill carries the end of Monday's first candle, 08:00.
            int day = Enumerable.Range(0, Days).Single(d => Market.Midnight(d) - (16 * Market.Hour) == fill.EventTime.Value);
            int coin = Array.FindIndex(Market.Codes, c => Market.Perp(c) == fill.MarketKey);
            Assert.Equal(DayOfWeek.Monday, Market.First.AddDays(day).DayOfWeek);
            Assert.True(Market.First.AddDays(day) > new DateOnly(2021, 1, 1));
            Assert.Equal(Market.Step(rows, coin, day, 0), fill.LastPx.Value);
        }
    }

    [Fact]
    public void After_each_rebalancing_shorts_and_longs_are_about_equal()
    {
        Closes[] rows = Market.Wander(Coins, Days, 3);
        Dictionary<string, decimal> value = [];
        foreach (var week in Market.Run(Market.Data(rows), Coins).Fills.GroupBy(f => f.EventTime.Value).Take(1))
        {
            foreach (var fill in week)
            {
                value[fill.MarketKey.ToString()] = (fill.Side == OrderSide.Buy ? 1m : -1m) * fill.LastQty.Value * fill.LastPx.Value;
            }
        }

        Assert.Equal(4, value.Count);
        Assert.InRange(value.Values.Sum(), -50m, 50m);
        Assert.InRange(value.Values.Sum(Math.Abs), 97_900m, 98_100m);
    }

    [Fact]
    public void Funding_moves_money_from_longs_to_shorts_at_eight_in_the_morning_already()
    {
        Closes[] rows = Market.Wander(Coins, 75, 4);
        using BacktestEngine engine = Market.Engine(Market.Strategy(Coins), Market.Data(rows, 0.01m), Coins);
        engine.Run();
        BacktestResult result = engine.GetResult();
        long first = result.Fills[0].EventTime.Value;
        var payments = result.Funding.ToArray();
        Assert.NotEmpty(payments);
        Assert.Equal(first + (Market.Hour / 3600), payments[0].Timestamp.Value);
        Assert.All(payments, p => Assert.Equal(p.Quantity > 0m, p.Amount < 0m));
    }

    [Fact]
    public void Changing_later_prices_changes_no_earlier_fill()
    {
        const int cut = Days - 30;
        Closes[] rows = Market.Wander(Coins, Days, 5);
        Closes[] other = [.. rows[..cut], .. Market.Wander(Coins, 30, 99)];
        string first = Market.Print(Market.Run(Market.Data(rows), Coins), Market.Midnight(cut - 1));
        Assert.NotEmpty(first);
        Assert.Equal(first, Market.Print(Market.Run(Market.Data(other), Coins), Market.Midnight(cut - 1)));
    }

    [Fact]
    public void A_missing_candle_on_Sunday_moves_the_decision_to_the_next_full_day()
    {
        Closes[] rows = Market.Wander(Coins, Days, 6);
        int sunday = Enumerable.Range(70, 7).Single(d => Market.First.AddDays(d).DayOfWeek == DayOfWeek.Sunday);
        BacktestResult result = Market.Run(Market.Data(rows, missing: (coin, day) => coin == 2 && day == sunday), Coins);
        Assert.DoesNotContain(result.Fills, f => f.EventTime.Value == Market.Midnight(sunday) + (8 * Market.Hour));
        Assert.Contains(result.Fills, f => f.EventTime.Value == Market.Midnight(sunday + 1) + (8 * Market.Hour));
    }

    [Fact]
    public void Two_runs_are_the_same()
    {
        Closes[] rows = Market.Wander(Coins, Days, 7);
        string first = Market.Print(Market.Run(Market.Data(rows, 0.0001m), Coins));
        Assert.NotEmpty(first);
        Assert.Equal(first, Market.Print(Market.Run(Market.Data(rows, 0.0001m), Coins)));
    }

    [Fact]
    public void A_saved_strategy_goes_on_with_the_same_history_and_target()
    {
        Closes[] rows = Market.Wander(Coins, Days, 8);
        SeoulPriceStrategy before = Market.Strategy(Coins);
        using BacktestEngine first = Market.Engine(before, Market.Data(rows), Coins);
        first.Run();
        SeoulPriceStrategy after = Market.Strategy(Coins);
        using BacktestEngine second = Market.Engine(after, Market.Data(rows, from: Days - 1), Coins);
        second.Cache.SaveRuntimeModuleState(after.RuntimeModuleId, before.Save());
        after.Load();
        Assert.NotNull(before.Target);
        Assert.Equal(before.Target, after.Target);
        Assert.Equal(before.Save().Values.Single(), after.Save().Values.Single());
    }

    [Fact]
    public void Settings_that_make_no_sense_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new SeoulPriceStrategy(new SeoulPriceConfig { Coins = ["XRP", "ETH"] }));
        Assert.Throws<ArgumentException>(() => new SeoulPriceStrategy(new SeoulPriceConfig { Coins = ["XRP", "ETH", "ETH"] }));
        Assert.Throws<ArgumentException>(() => new SeoulPriceStrategy(new SeoulPriceConfig { Coins = ["XRP", "ETH", "BTC"] }));
        Assert.Throws<ArgumentException>(() => new SeoulPriceStrategy(new SeoulPriceConfig { Coins = ["XRP", "ETH", "ADA"], Band = 1 }));
    }
}
