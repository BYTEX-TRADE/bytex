using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Sireadell.ThereAndBack.Tool;

namespace Sireadell.ThereAndBack.Tests;

/// <summary>End to end through the Engine's own backtest.</summary>
public sealed class StrategyBacktestTests
{
    private static readonly Plan Free = new() { Cost = 0m, Balance = 4_000m };

    [Fact]
    public void There_and_back()
    {
        // The worked example, with a day in between. Orders fill at the open after the close that decided them.
        DayCandle[][] coins = [Run.Closes(100m, 100m, 400m, 400m, 100m, 100m), Run.Closes(100m, 100m, 100m, 100m, 100m, 100m)];
        (decimal[] equity, BacktestResult result) = Run.InEngine(coins, Free);
        Assert.Equal([4_000m, 4_000m, 7_000m, 7_000m, 5_250m, 5_250m], equity.Select(e => decimal.Round(e, 1)));

        // 10 less 5.8333 coins are sold and 11.6667 less 10 are bought, in lots of 0.0001.
        long third = Run.Table(coins).Days[3];
        Assert.Equal([(OrderSide.Sell, 4.1666m, 400m), (OrderSide.Buy, 1.6666m, 100m)],
            result.Fills.Where(f => f.EventTime.Value == third).Select(f => (f.Side, f.LastQty.Value, f.LastPx.Value)));
        Assert.Equal(4_000m, Run.InEngine(coins, Free with { Trigger = "never" }).Equity[^1]);
    }

    [Fact]
    public void Nothing_is_traded_before_one_percent_can_be_banked()
    {
        // One coin up by x: the harvest is (1 + x) / 2 / sqrt(x). At 1.30 it is 0.86 %, at 1.35 1.13 %.
        Assert.Single(Run.InEngine([Run.Closes(100m, 100m, 130m, 130m)], Free).Result.Fills);
        Assert.Equal(2, Run.InEngine([Run.Closes(100m, 100m, 135m, 135m)], Free).Result.Fills.Count);

        // With a cost of 2 % per fill the trade costs 0.15 %, which leaves 0.98 %.
        Assert.Single(Run.InEngine([Run.Closes(100m, 100m, 135m, 135m)], Free with { Cost = 0.02m }).Result.Fills);
    }

    [Theory]
    [InlineData("squareRoot", "harvest")]
    [InlineData("squareRoot", "calendar")]
    [InlineData("equal", "harvest")]
    [InlineData("drift", "harvest")]
    [InlineData("squareRoot", "never")]
    public void The_replay_makes_the_same_account_on_every_day(string split, string trigger)
    {
        for (int seed = 1; seed <= 3; seed++)
        {
            DayCandle[][] coins = Sample.Data(500, seed);
            Plan plan = new() { Split = split, Trigger = trigger };
            (decimal[] equity, BacktestResult result) = Run.InEngine(coins, plan);
            Replica replay = Replica.Run(Run.Table(coins), plan);
            Assert.Equal(result.Fills.Count, replay.Fills.Count);
            Assert.True(equity.Zip(replay.Equity, (a, b) => Math.Abs(a - b)).Max() < 0.0001m);
            Assert.InRange(replay.Banked.Count, trigger == "never" ? 1 : 3, trigger == "never" ? 1 : 100);
        }
    }

    [Fact]
    public void The_promise_holds_on_every_day_of_made_up_markets()
    {
        for (int seed = 10; seed < 20; seed++)
        {
            Market market = Run.Table(Sample.Data(700, seed));
            Assert.True(Check.Promise(market, new Plan(), Replica.Run(market, new Plan())));
        }
    }

    [Fact]
    public void A_market_that_ends_is_kept_at_its_last_price_and_the_rest_goes_on()
    {
        // The second coin has no candle from day 4 on. Days 4 and 5 pause; the first coin's jump on day 4 is acted on at 6.
        DayCandle[][] coins = [Run.Closes(100m, 100m, 100m, 100m, 400m, 400m, 400m, 400m, 400m), Run.Closes(100m, 100m, 100m, 80m)];
        (decimal[] equity, BacktestResult result) = Run.InEngine(coins, Free);
        long[] days = Run.Table(coins).Days;
        Assert.Equal(3, result.Fills.Count);
        Assert.Equal((days[7], OrderSide.Sell), (result.Fills[^1].EventTime.Value, result.Fills[^1].Side));
        Assert.Equal(2_000m + 4_000m + 800m, equity[^1], 1);

        // The dollars of the sale and the dead coin together do the work of the dollars the proof asks for.
        decimal live = 6_800m / 2m * 2m / (2m + (decimal)Math.Sqrt(0.8));
        Assert.Equal(10m - (live / 400m), result.Fills[^1].LastQty.Value, 3);
    }

    [Fact]
    public void A_market_that_falls_to_nothing_costs_its_share_once()
    {
        DayCandle[] dying = Run.Closes(100m, 100m, 100m, 100m);
        DayCandle[][] coins = [Run.Closes([.. Enumerable.Repeat(100m, 12)]), [.. dying, Binance.Worthless(dying)]];
        (decimal[] equity, BacktestResult result) = Run.InEngine(coins, Free);
        Assert.Equal(3_000m, equity[4], 2);
        Assert.Equal(3_000m, equity[^1], 2);

        // Its last order is never filled and is given up.
        Assert.All(result.Orders.Where(o => o.Status != OrderStatus.Filled), o => Assert.Equal(OrderStatus.Canceled, o.Status));
        Assert.Equal(equity, Replica.Run(Run.Table(coins), Free).Equity);
    }

    [Fact]
    public void An_order_larger_than_a_tenth_of_the_volume_is_cut_and_the_replay_knows_it()
    {
        DayCandle[] thin = Run.Closes(100m, 100m, 100m, 160m, 160m, 160m);
        thin[1] = thin[1] with { Volume = 60m };
        DayCandle[][] coins = [thin, Run.Closes(100m, 100m, 100m, 100m, 100m, 100m)];
        (decimal[] equity, BacktestResult result) = Run.InEngine(coins, Free);
        Assert.Equal(6m, result.Fills.First(f => f.MarketKey == Binance.Key("AAA")).LastQty.Value);
        Replica replay = Replica.Run(Run.Table(coins), Free);
        Assert.Equal(1, replay.Cut);
        Assert.Equal(equity, replay.Equity);
    }

    [Fact]
    public void Two_runs_are_the_same()
    {
        DayCandle[][] coins = Sample.Data(400, 1);
        string first = Run.Print(Run.InEngine(coins).Result);
        Assert.NotEmpty(first);
        Assert.Equal(first, Run.Print(Run.InEngine(coins).Result));
    }

    [Fact]
    public void A_restart_trades_as_the_unbroken_run_does()
    {
        // The rule decides at the close of day 112 (counted from 0). A stop the evening before changes nothing.
        DayCandle[][] coins = [.. Sample.Data(300, 2).Take(3)];
        (string whole, int rebalances, string end) = Restarted(coins, coins[0].Length);
        Assert.True(rebalances > 2);
        (string fills, int again, string last) = Restarted(coins, 112);
        Assert.Equal(whole, fills);
        Assert.Equal(end, last);
        Assert.Equal(rebalances, again);
    }

    [Fact]
    public void Orders_lost_in_a_stop_are_decided_again()
    {
        // A stop right after that decision withdraws its orders. The count goes on, and it trades one day later.
        DayCandle[][] coins = [.. Sample.Data(300, 2).Take(3)];
        long[] days = Run.Table(coins).Days;
        (string whole, int rebalances, _) = Restarted(coins, coins[0].Length);
        (string late, int again, _) = Restarted(coins, 113);
        Assert.Equal(rebalances, again);
        Assert.Contains($"{days[113]}:", whole, StringComparison.Ordinal);
        Assert.DoesNotContain($"{days[113]}:", late, StringComparison.Ordinal);
        Assert.Contains($"{days[114]}:", late, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.0, 0.0015, 30)]
    [InlineData(0.01, 0.1, 30)]
    [InlineData(0.01, 0.0015, 0)]
    public void Settings_that_make_no_sense_are_refused(double harvest, double cost, int days) => Assert.Throws<ArgumentOutOfRangeException>(() =>
        new BasketStrategy(new BasketConfig { Coins = ["AAA"], MinHarvest = (decimal)harvest, Cost = (decimal)cost, EveryDays = days }));

    /// <summary>Stops after some days, saves, and goes on in a new Engine that begins with the dollars and coins of the first.</summary>
    private static (string Fills, int Rebalances, string Basket) Restarted(DayCandle[][] coins, int stop)
    {
        BasketConfig config = new() { StrategyId = new StrategyId("ThereAndBack-T"), Coins = Sample.Coins[..coins.Length] };
        BasketStrategy before = new(config);
        using BacktestEngine first = Engine(before, [new Money(100_000m, Currencies.USDT)], [.. coins.Select(c => c[..stop])]);
        first.Run();
        string fills = Run.Print(first.GetResult());
        if (stop == coins[0].Length)
        {
            return (fills, before.Rebalances, before.Basket!.Save());
        }

        BasketStrategy after = new(config);
        Basket basket = before.Basket!;
        Money[] balances = [new Money(basket.Cash, Currencies.USDT), .. basket.Held.Select((h, i) => new Money(h, Currency.FromCode(Sample.Coins[i])))];
        using BacktestEngine second = Engine(after, balances, [.. coins.Select(c => c[stop..])]);
        second.Cache.SaveRuntimeModuleState(after.RuntimeModuleId, before.Save());
        after.Load();
        second.Run();
        return (fills + "|" + Run.Print(second.GetResult()), after.Rebalances, after.Basket!.Save());
    }

    private static BacktestEngine Engine(BasketStrategy strategy, Money[] balances, DayCandle[][] coins)
    {
        BacktestEngine engine = new(new BacktestEngineConfig());
        foreach (string code in Sample.Coins.Take(coins.Length))
        {
            engine.AddInstrument(Sample.Pair(code));
        }

        engine.AddVenue(new SimulatedVenueConfig { Venue = Binance.Venue, AccountType = AccountType.Cash, StartingBalances = balances, FeeModel = new PercentFeeModel(0.0015m) });
        engine.AddData(Run.Data(coins).OrderBy(d => d.EventTime.Value));
        engine.AddStrategy(strategy);
        return engine;
    }
}
