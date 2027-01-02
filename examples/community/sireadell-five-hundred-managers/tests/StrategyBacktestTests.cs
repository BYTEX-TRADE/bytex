using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;

namespace Sireadell.FiveHundredManagers.Tests;

/// <summary>The strategy in the real Engine, over made-up markets.</summary>
public sealed class StrategyBacktestTests
{
    private const int Coins = 6;
    private const int Days = 150;
    private const string From = "2020-01-01";

    [Theory]
    [MemberData(nameof(Modes))]
    public void Every_mode_trades_without_a_refused_order_and_never_spends_more_than_it_has(Mode mode)
    {
        using BacktestEngine engine = Market.Engine(Market.Strategy(Coins, mode, From), Market.Wander(Coins, Days, 1));
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        Assert.NotEmpty(result.Fills);
        Assert.DoesNotContain(result.Orders, o => o.Status is OrderStatus.Denied or OrderStatus.Rejected);

        decimal cash = 100_000m;
        Dictionary<string, decimal> held = [];
        foreach (var fill in result.Fills)
        {
            string key = fill.MarketKey.ToString();
            decimal sign = fill.Side == OrderSide.Buy ? 1m : -1m;
            cash -= (sign * fill.LastQty.Value * fill.LastPx.Value) + fill.Commission.Amount;
            held[key] = held.GetValueOrDefault(key) + (sign * fill.LastQty.Value);
            Assert.True(cash >= 0m);
            Assert.True(held[key] >= 0m);
        }
    }

    public static TheoryData<Mode> Modes() => [.. Enum.GetValues<Mode>()];

    [Fact]
    public void Every_fill_is_at_the_open_of_the_day_after_a_decision()
    {
        Candle[][] rows = Market.Wander(Coins, Days, 2);
        BacktestResult result = Market.Run(rows, Mode.Rule, From);
        Assert.NotEmpty(result.Fills);
        foreach (var fill in result.Fills)
        {
            int day = Enumerable.Range(0, Days).Single(d => Market.Stamp(d).Value == fill.EventTime.Value);
            int coin = Array.FindIndex(Market.Codes, c => Market.Key(c) == fill.MarketKey);
            decimal price = fill.LastPx.Value;
            Assert.True(price == (decimal)rows[day][coin].Open);
        }
    }

    [Fact]
    public void Changing_later_candles_changes_no_earlier_fill()
    {
        const int cut = Days - 30;
        Candle[][] rows = Market.Wander(Coins, Days, 3);
        Candle[][] other = [.. rows[..cut], .. rows[cut..].Select(r => r.Select(c => new Candle(c.Open * 2, c.High * 3, c.Low * 2, c.Close * 3, c.Volume * 5)).ToArray())];
        static string Before(BacktestResult r) => string.Join('|', Market.Print(r).Split('|').Where(f => f.Length > 0 && long.Parse(f.Split(':')[0], System.Globalization.CultureInfo.InvariantCulture) <= Market.Stamp(cut - 1).Value));
        string first = Before(Market.Run(rows, Mode.Rule, From));
        Assert.NotEmpty(first);
        Assert.Equal(first, Before(Market.Run(other, Mode.Rule, From)));
    }

    [Fact]
    public void Two_runs_are_the_same()
    {
        Candle[][] rows = Market.Wander(Coins, Days, 4);
        string first = Market.Print(Market.Run(rows, Mode.Rule, From));
        Assert.NotEmpty(first);
        Assert.Equal(first, Market.Print(Market.Run(rows, Mode.Rule, From)));
    }

    [Fact]
    public void A_saved_strategy_goes_on_with_the_same_history_and_target()
    {
        Candle[][] rows = Market.Wander(Coins, Days, 5);
        FiveHundredManagersStrategy before = Market.Strategy(Coins, Mode.Rule, From);
        using BacktestEngine first = Market.Engine(before, rows);
        first.Run();
        FiveHundredManagersStrategy after = Market.Strategy(Coins, Mode.Rule, From);
        Assert.Null(after.Target);
        using BacktestEngine second = Market.Engine(after, rows, Days - 1);
        second.Cache.SaveRuntimeModuleState(after.RuntimeModuleId, before.Save());
        after.Load();
        Assert.NotNull(before.Target);
        Assert.Equal(before.Target, after.Target);
        Assert.Equal(before.Save().Values.Single(), after.Save().Values.Single());
    }

    [Fact]
    public void Settings_that_make_no_sense_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new FiveHundredManagersStrategy(new FiveHundredManagersConfig { Coins = [] }));
        Assert.Throws<ArgumentException>(() => new FiveHundredManagersStrategy(new FiveHundredManagersConfig { Coins = ["BTC", "BTC"] }));
        Assert.Throws<ArgumentException>(() => new FiveHundredManagersStrategy(new FiveHundredManagersConfig { Coins = ["BTC"], Band = 1 }));
    }
}
