using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Penguinpecker.Dejavu.Tests;

public sealed class StrategyTests
{
    private static readonly DejavuConfig _routerOnly = new() { CrowdShare = 0m };
    private static readonly DejavuConfig _crowdOnly = new() { RouterShare = 0m, CrowdShare = 1m };

    [Fact]
    public void The_router_shorts_where_shorts_are_paid_most_and_holds_the_same_number_of_coins()
    {
        BacktestResult result = new World { Config = _routerOnly, Funding = (venue, coin, _) => coin == "SOL" ? (venue == "KUCOIN" ? 0.40 : 0.15) : 0 }.Run(out Dejavu strategy);

        Assert.Equal("KUCOIN", strategy.Routes["SOL"]);
        Assert.All(strategy.Routes.Where(r => r.Key != "SOL"), r => Assert.Null(r.Value));
        Dictionary<MarketKey, decimal> held = World.Held(result, 79);
        decimal shorted = held[Markets.Perpetual("KUCOIN", "SOL")], bought = held[Markets.Spot("SOL")];
        Assert.True(shorted < 0m);
        Assert.Equal(-shorted, bought);
        Assert.True(result.Funding.Sum(f => f.Amount) > 0m);
    }

    [Fact]
    public void The_router_does_nothing_for_funding_that_does_not_pay_for_the_trouble()
    {
        BacktestResult result = new World { Config = _routerOnly, Funding = (_, _, _) => 0.09 }.Run();

        Assert.Empty(result.Fills);
    }

    [Fact]
    public void A_pair_is_closed_on_both_sides_when_its_funding_dries_up()
    {
        BacktestResult result = new World { Config = _routerOnly, Funding = (_, coin, day) => coin == "ETH" && day < 65 ? 0.30 : 0.0 }.Run(out Dejavu strategy);

        Assert.Contains(World.Held(result, 62), h => h.Value < 0m);
        Assert.Null(strategy.Routes["ETH"]);
        Assert.All(World.Held(result, 79), h => Assert.Equal(0m, h.Value));
    }

    [Fact]
    public void A_pair_moves_when_another_exchange_pays_clearly_more_and_stays_hedged()
    {
        BacktestResult result = new World { Config = _routerOnly, Funding = (venue, coin, day) => coin != "XRP" ? 0 : (venue, day) switch { ("BYBIT", < 65) => 0.30, ("HYPERLIQUID", >= 65) => 0.50, _ => 0.12 } }.Run(out Dejavu strategy);

        Assert.True(World.Held(result, 64)[Markets.Perpetual("BYBIT", "XRP")] < 0m);
        Assert.Equal("HYPERLIQUID", strategy.Routes["XRP"]);
        Dictionary<MarketKey, decimal> held = World.Held(result, 79);
        Assert.Equal(0m, held[Markets.Perpetual("BYBIT", "XRP")]);
        Assert.Equal(0m, held.Values.Sum());
    }

    [Fact]
    public void No_exchange_carries_more_than_half_of_the_pairs()
    {
        new World { Config = _routerOnly, Funding = (venue, _, _) => venue == "BYBIT" ? 0.60 : 0.20 }.Run(out Dejavu strategy);

        Assert.Equal(8, strategy.Routes.Values.Count(v => v is not null));
        Assert.Equal(4, strategy.Routes.Values.Count(v => v == "BYBIT"));
    }

    [Fact]
    public void A_transfer_takes_from_one_account_what_it_gives_the_other_less_its_fee()
    {
        BacktestResult result = new World { Config = _routerOnly, Funding = (venue, _, _) => venue == "BYBIT" ? 0.60 : 0.20 }.Run();

        Assert.NotEmpty(result.ModuleCharges);
        Assert.All(result.ModuleCharges.GroupBy(c => c.Timestamp), moment => Assert.Equal(-Treasury.Fee * moment.Count() / 2, moment.Sum(c => c.Amount)));
    }

    [Fact]
    public void The_crowd_book_is_short_what_everybody_is_long_and_long_what_nobody_wants()
    {
        // DDD is the coin most accounts are long, BTC the one fewest are.
        new World { Config = _crowdOnly }.Run(out Dejavu strategy);

        Assert.True(strategy.CrowdWeights["DDD"] < 0);
        Assert.True(strategy.CrowdWeights["CCC"] < 0);
        Assert.True(strategy.CrowdWeights["BTC"] > 0);
        Assert.InRange(strategy.CrowdWeights.Values.Sum(), -0.001, 0.001);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void A_shaped_book_has_no_net_dollars_no_net_bitcoin_and_no_oversized_coin(int seed)
    {
        Random random = new(seed);
        double[] weights = [.. Enumerable.Range(0, 30).Select(_ => random.NextDouble() - 0.5)], beta = [.. Enumerable.Range(0, 30).Select(_ => 0.5 + random.NextDouble())];

        Dejavu.Shape(weights, beta, 0.08);

        Assert.Equal(1.0, weights.Sum(Math.Abs), 9);
        Assert.Equal(0.0, weights.Sum(), 9);
        Assert.Equal(0.0, weights.Zip(beta).Sum(p => p.First * p.Second), 9);
        Assert.All(weights, w => Assert.InRange(Math.Abs(w), 0, 0.09)); // the last pass may lift a coin a little over
    }

    [Fact]
    public void A_coin_that_collapses_under_the_book_is_sold_the_same_day_and_left_alone_for_a_month()
    {
        // Nobody wants BBB, so the book buys it. On day 66 it loses more than half.
        BacktestResult result = new World { Days = 90, Config = _crowdOnly, Crowd = (coin, _) => coin == "BBB" ? 0.5 : 2 + (Array.IndexOf(World.Coins, coin) * 0.1), Drift = (coin, day) => coin == "BBB" && day >= 66 ? 0.45 : 1 }.Run();

        MarketKey market = Markets.Perpetual(Markets.Hub, "BBB");
        Assert.True(World.Held(result, 65)[market] > 0m);
        Assert.Equal(0m, World.Held(result, 66)[market]);
        Assert.DoesNotContain(result.Fills, f => f.MarketKey == market && f.EventTime >= World.At(67));
    }

    [Fact]
    public void Losing_fifteen_percent_closes_everything_and_nothing_is_opened_again()
    {
        // The crowd is right for once: what it holds doubles in small steps, too small for the one-coin rule.
        BacktestResult result = new World { Days = 100, Config = _crowdOnly, Drift = (coin, day) => day < 62 ? 1 : Math.Pow(Array.IndexOf(World.Coins, coin) >= 6 ? 1.05 : 0.96, day - 62) }.Run(out Dejavu strategy);

        Assert.True(strategy.Stopped);
        Assert.All(World.Held(result, 99), h => Assert.Equal(0m, h.Value));
        UnixNanos last = result.Fills.Max(f => f.EventTime);
        Assert.True(last < World.At(95), "it went on trading after the stop");
    }

    [Fact]
    public void Wild_options_make_the_crowd_book_smaller()
    {
        decimal Traded(double dvol) => new World { Config = _crowdOnly, Dvol = dvol }.Run().Fills.Where(f => f.EventTime < World.At(61)).Sum(f => f.LastQty.Value * f.LastPx.Value);

        Assert.True(Traded(300) < Traded(40) * 0.5m);
    }

    [Fact]
    public void A_contract_that_dies_is_sold_for_as_long_as_there_is_a_price_and_then_left_alone()
    {
        BacktestResult result = new World { Config = _crowdOnly, Crowd = (coin, _) => coin == "AAA" ? 0.5 : 2 + (Array.IndexOf(World.Coins, coin) * 0.1), Dies = coin => coin == "AAA" ? 70 : int.MaxValue }.Run();

        MarketKey market = Markets.Perpetual(Markets.Hub, "AAA");
        Assert.True(World.Held(result, 68)[market] > World.Held(result, 71)[market]);
        Assert.Contains(result.Orders, o => o.MarketKey == market && o.CreatedTime >= World.At(70));
        Assert.DoesNotContain(result.Orders, o => o.MarketKey == market && o.CreatedTime >= World.At(71));
    }

    [Fact]
    public void Nothing_done_before_a_day_depends_on_what_happens_after_it()
    {
        World Until(int changes) => new()
        {
            Funding = (venue, coin, day) => day >= changes ? 0.9 : coin is "BTC" or "SOL" && venue != "BINANCE" ? 0.25 : 0.05,
            Drift = (_, day) => day >= changes ? 3 : 1,
            Crowd = (coin, day) => day >= changes ? 5 - (Array.IndexOf(World.Coins, coin) * 0.3) : 1 + (Array.IndexOf(World.Coins, coin) * 0.2),
        };

        BacktestResult calm = Until(int.MaxValue).Run(), changed = Until(72).Run();

        FillReportRow[] Before(BacktestResult r) => [.. r.Fills.Where(f => f.EventTime < World.At(72))];
        Assert.NotEmpty(Before(calm));
        Assert.Equal(Before(calm), Before(changed));
        Assert.NotEqual(calm.Fills.Count, changed.Fills.Count);
    }

    [Fact]
    public void The_same_market_gives_the_same_trades_twice()
    {
        World world = new() { Funding = (venue, _, _) => venue == "KUCOIN" ? 0.3 : 0.1 };

        Assert.Equal(world.Run().Fills, world.Run().Fills);
    }

    [Fact]
    public void Settings_that_contradict_each_other_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new Dejavu(new DejavuConfig { RouterShare = 0.9m, CrowdShare = 0.2m }));
        Assert.Throws<ArgumentException>(() => new Dejavu(new DejavuConfig { EnterFunding = 0.02 }));
        Assert.Throws<ArgumentException>(() => new Dejavu(new DejavuConfig { Venues = ["BYBIT", "BINANCE"] }));
    }
}
