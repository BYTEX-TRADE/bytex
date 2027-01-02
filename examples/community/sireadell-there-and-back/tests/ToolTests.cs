using Bytex.Core.Model.Data;
using Sireadell.ThereAndBack.Tool;

namespace Sireadell.ThereAndBack.Tests;

public sealed class ToolTests
{
    [Theory]
    [InlineData("1577836800000,7195.24000000,7255.00000000,7175.15000000,7200.85000000,16792.38816500,1577923199999,121214452.11606228,194010")]
    [InlineData("1577836800000000,7195.24,7255,7175.15,7200.85,16792.388165,1577923199999999,121214452.11606228,194010")]
    public void A_candle_is_read_in_either_unit_of_time(string line)
    {
        DayCandle candle = Archive.Parse(line)!.Value;
        Assert.Equal((new DateOnly(2020, 1, 1), 7195.24m, 7200.85m, (2, 6)), (candle.Day, candle.Open, candle.Close, candle.Decimals));
        Bar bar = Binance.ToBar(Binance.Pair("BTC", 2, 6), candle);
        Assert.Equal(1_577_923_200_000_000_000L, bar.EventTime.Value);   // the end of its day
        Assert.Null(Archive.Parse("open_time,open,high,low,close,volume,close_time,quote_volume"));
        Assert.Throws<InvalidOperationException>(() => Binance.ToBar(Binance.Pair("BTC", 1, 6), candle));
    }

    [Fact]
    public void A_pool_without_fees_is_worth_the_root_of_its_price()
    {
        // 1,000 USDT: 500 dollars and 5 coins at 100. At 400 the product 2,500 is kept by 1,000 dollars and 2.5 coins.
        Pools pool = new(1_000m, [100m]);
        Assert.Equal(2_000m, pool.Move([400m]), 20);

        // A trader took 2.5 coins, worth 1,000 at the market, and paid 500 for them.
        Assert.Equal(500m, pool.Lost, 20);
        Assert.Equal(1_000m, pool.Move([100m]), 20);

        // On the way back 2.5 coins went in, worth 250, and 500 dollars came out.
        Assert.Equal(750m, pool.Lost, 20);
    }

    [Fact]
    public void The_floor_is_the_value_of_one_pool_per_coin_on_any_road()
    {
        Random random = new(9);
        decimal[] first = [100m, 3m, 0.0002m, 41_000m];
        Pools pools = new(100_000m, first);
        decimal[] prices = [.. first];
        for (int day = 0; day < 2_000; day++)
        {
            prices = [.. prices.Select(p => p * (decimal)Math.Exp((random.NextDouble() - 0.5) * 0.4))];
            decimal floor = 100_000m * prices.Zip(first, (p, s) => Basket.Root(p / s, 2)).Average();
            Assert.Equal(1.0, (double)(pools.Move(prices) / floor), 12);
        }

        Assert.True(pools.Lost > 0m);
    }

    [Fact]
    public void The_harvest_is_what_traders_take_from_the_pools()
    {
        // The account and the pools are both moved at the same moments, without costs.
        Random random = new(3);
        Basket basket = new(3, 9_000m, Split.SquareRoot, 0m);
        Array.Fill(basket.Price, 10m);
        Pools pools = new(9_000m, basket.Price);
        for (int step = 0; step < 200; step++)
        {
            decimal before = pools.Lost;
            decimal worth = pools.Move(basket.Price);
            if (step > 0)
            {
                Assert.Equal((double)((pools.Lost - before) / worth), (double)(basket.Harvest() - 1m), 12);
            }

            (decimal[] change, _) = basket.Plan(new bool[3], (_, amount) => amount, 0m);
            for (int i = 0; i < 3; i++)
            {
                basket.Fill(i, change[i], basket.Price[i], 0m);
            }

            basket.Settle([.. basket.Price]);
            for (int i = 0; i < 3; i++)
            {
                basket.Price[i] *= (decimal)Math.Exp((random.NextDouble() - 0.5) * 0.8);
            }
        }
    }

    [Fact]
    public void A_successor_continues_and_nothing_trades_on_the_days_between()
    {
        DayCandle[] own = Run.Closes(100m, 90m);
        DayCandle[] next = [Sample.Candle(4, 91m, 92m)];
        DayCandle[] all = Binance.Follow(own, next);
        Assert.Equal([100m, 90m, 90m, 90m, 92m], all.Select(c => c.Close));
        Assert.Equal([0m, 0m], all[2..4].Select(c => c.Volume));
        Assert.Equal(all.Select((_, i) => own[0].Day.AddDays(i)), all.Select(c => c.Day));
        Assert.Equal(0.000001m, Binance.Worthless(own).Close);
    }

    [Theory]
    [InlineData("USDC", true)]
    [InlineData("BTCUP", true)]
    [InlineData("WBTC", true)]
    [InlineData("JUP", false)]
    [InlineData("MATIC", false)]
    public void Some_names_are_not_coins(string code, bool excluded) => Assert.Equal(excluded, Ranking.Excluded(code) is not null);

    [Fact]
    public void A_catalog_is_never_written_twice()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Dictionary<string, string> options = new() { ["catalog"] = Path.Combine(folder, "catalog"), ["days"] = "5" };
            Assert.Equal(0, Sample.Run(options));
            Assert.Throws<InvalidOperationException>(() => Sample.Run(options));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Shuffled_days_end_at_the_same_prices()
    {
        Market market = Run.Table([.. Sample.Data(300, 4).Select(c => c.ToArray())]);
        Market other = Controls.Shuffled(market, new Random(1));
        decimal[] last = market.Carried()[^1];
        Assert.All(Enumerable.Range(0, 10), c => Assert.Equal(1.0, (double)(other.Close[^1][c] / last[c]), 12));
        Assert.NotEqual(market.Close[150], other.Close[150]);
    }

    [Fact]
    public void Better_for_its_drawdown_is_not_fooled_by_losses()
    {
        Performance deep = Performance.Of(100m, [120m, 40m, 80m]);
        Performance calm = Performance.Of(100m, [99m, 90m]);
        Assert.Equal((-20m, 66.67m), (deep.ReturnPercent, decimal.Round(deep.DrawdownPercent, 2)));
        Assert.True(deep.Ratio > calm.Ratio * 3 && calm.Beats(deep) && !deep.Beats(calm));
        Assert.True(Performance.Of(100m, [50m, 101m]).Beats(calm));
    }
}
