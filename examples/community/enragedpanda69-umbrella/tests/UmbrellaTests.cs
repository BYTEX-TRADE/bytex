using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace EnragedPanda69.Umbrella.Tests;

public sealed class UmbrellaTests
{
    [Theory]
    [InlineData(600)]
    [InlineData(300)]
    [InlineData(100)]
    public void However_far_the_coin_falls_in_a_month_the_loss_is_the_same(int price)
    {
        BacktestResult result = new World { Price = time => time < World.Start.AddDays(20) ? 1000m : price }.Run();

        // A coin loses 1,000 - price. Half of that comes back from the short. The put on the other half was bought for 22 and is sold
        // for 900 - price + 18, so of each insured coin 104 is lost whatever the price. Fees were taken on the way in.
        decimal coins = World.Held(result, 1, m => m == World.Coin), shorted = -World.Held(result, 1, m => m == World.Short), insured = World.Held(result, 1, World.IsPut);
        decimal fees = (coins * 1000m * 0.001m) + (shorted * 1000m * 0.0005m) + (insured * 1000m * 0.0003m);
        decimal expected = 100_000m - ((coins - shorted) * (1000m - price)) + (insured * (900m - price + 18m - 22m)) - fees;
        Assert.Equal(expected, World.Worth(result, 2), 4);
        Assert.InRange(World.Worth(result, 2), 94_600m, 94_900m);
    }

    [Fact]
    public void Half_of_every_coin_is_short_and_half_is_insured_and_nothing_is_borrowed()
    {
        // Prices of 1,000 and 1,040 and 1,160. The strikes nearest to 90% of them are 900, 900 and 1,000.
        BacktestResult result = new World { Months = 3, Price = time => 1000m + (40m * (time.Month - 1) * (time.Month - 1)) }.Run();

        decimal before = 0m;
        for (int month = 1; month <= 3; month++)
        {
            decimal coins = World.Held(result, month, m => m == World.Coin), insured = World.Held(result, month, World.IsPut), price = 1000m + (40m * (month - 1) * (month - 1));
            Assert.InRange((coins / 2m) + World.Held(result, month, m => m == World.Short), 0m, 0.0001m);
            Assert.InRange(insured, (coins / 2m) - 0.0051m, (coins / 2m) + 0.0051m);

            // At midnight the old put stands at its bid, so only the fee for selling it is missing. The new one costs 22 and its fee, and
            // the rest goes into coins, each with the fees of buying and shorting it.
            decimal worth = World.Worth(result, month) - (before * price * 0.0003m), left = worth - (insured * (22m + (price * 0.0003m)));
            Assert.Equal(Math.Floor(left / (price * 1.0015m) * 10_000m) / 10_000m, coins);
            before = insured;

            // Eight hours later nothing has moved, and what is left beside the coins and the put is a little cash and not a debt.
            decimal cash = result.EquityCurves[Currencies.USDT].First(p => p.Timestamp > World.At(month)).Equity - (coins * price) - (insured * 20m);
            Assert.InRange(cash, 0m, worth * 0.002m);
        }
    }

    [Fact]
    public void The_put_nearest_to_ninety_percent_ending_on_the_last_friday_of_next_month_is_bought_once_and_sold_at_the_bid()
    {
        BacktestResult result = new World { Months = 3 }.Run();

        FillReportRow[] puts = [.. result.Fills.Where(f => World.IsPut(f.MarketKey))];
        Assert.Equal(
            ["BTC-USD-240223-900-P Buy 22", "BTC-USD-240223-900-P Sell 18", "BTC-USD-240329-900-P Buy 22", "BTC-USD-240329-900-P Sell 18", "BTC-USD-240426-900-P Buy 22"],
            puts.Select(f => $"{f.MarketKey.Symbol} {f.Side} {f.LastPx.Value:0}"));
        Assert.Equal(puts[0].LastQty, puts[1].LastQty);

        // Nothing happens between two rolls, and at each the old put goes first, then the new one comes, then the coins, then the short.
        Assert.All(result.Fills, f => Assert.Equal((1, 0, 1), (f.EventTime.ToDateTimeOffset().Day, f.EventTime.ToDateTimeOffset().Hour, f.EventTime.ToDateTimeOffset().Minute)));
        Assert.Equal(["put", "coin", "short"], Kinds(result, 1));
        Assert.Equal(["put", "put", "coin", "short"], Kinds(result, 2));
    }

    [Fact]
    public void Each_option_trade_pays_three_hundredths_of_a_percent_of_the_coin_once()
    {
        BacktestResult result = new World { Months = 2 }.Run();

        FillReportRow[] puts = [.. result.Fills.Where(f => World.IsPut(f.MarketKey))];
        Assert.Equal(puts.Take(3).Select(f => -0.3m * f.LastQty.Value), result.ModuleCharges.Select(c => c.Amount));
        Assert.All(puts, f => Assert.Equal(0m, f.Commission.Amount));

        // The whole month by hand: the price stood still, so the put lost 4, and everything else is fees.
        decimal coins = World.Held(result, 1, m => m == World.Coin), shorted = -World.Held(result, 1, m => m == World.Short), insured = puts[0].LastQty.Value;
        Assert.Equal(100_000m - coins - (shorted * 0.5m) - (insured * 4.3m), World.Worth(result, 2), 4);
        Assert.Equal(100_000m - coins - (shorted * 0.5m) - (insured * 2.3m), World.Worth(result, 1, 15), 4); // a mark in between: 20 for what cost 22
    }

    [Theory]
    [InlineData(1000, 40, 0.3)]
    [InlineData(1000, 2, 0.25)]
    [InlineData(100000, 1000, 30)]
    public void An_option_fee_is_never_more_than_an_eighth_of_the_option(double coin, double premium, double fee) =>
        Assert.Equal((decimal)fee, Okx.OptionFee((decimal)coin, (decimal)premium));

    [Theory]
    [InlineData(0.001)]
    [InlineData(-0.002)]
    public void A_short_takes_funding_that_is_positive_and_pays_it_when_it_is_negative(double rate)
    {
        BacktestResult paid = new World { Months = 1, Funding = _ => (decimal)rate }.Run(), none = new World { Months = 1 }.Run();

        // January has 93 payments after the first midnight, which came before anything was held.
        decimal shorted = -World.Held(paid, 1, m => m == World.Short);
        Assert.Equal(93 * shorted * 1000m * (decimal)rate, World.Worth(paid, 2) - World.Worth(none, 2), 4);
        Assert.Equal(rate > 0, World.Worth(paid, 2) > World.Worth(none, 2));
    }

    [Fact]
    public void Of_two_strikes_equally_near_the_lower_one_is_taken()
    {
        BacktestResult result = new World { Months = 1, Strikes = _ => [950m, 850m] }.Run();
        Assert.Equal("BTC-USD-240223-850-P", Assert.Single(result.Fills, f => World.IsPut(f.MarketKey)).MarketKey.Symbol.Value);
    }

    [Theory]
    [InlineData("BTC", 0.0001, 0.01)]
    [InlineData("ETH", 0.001, 0.1)]
    public void Fees_margins_and_order_sizes_are_those_of_the_README(string coin, double step, double contract)
    {
        Instrument spot = Okx.Market(coin, perpetual: false), perpetual = Okx.Market(coin, perpetual: true), put = Okx.Put(coin, Okx.Expiry(World.Start), 900m, World.Start);
        Assert.Equal((0.001m, 0.001m, 0.10m, 0.10m, (decimal)step), (spot.MakerFee, spot.TakerFee, spot.MarginInit, spot.MarginMaint, spot.SizeIncrement.Value));
        Assert.Equal((0.0005m, 0.0005m, 0.10m, 0.01m, (decimal)step), (perpetual.MakerFee, perpetual.TakerFee, perpetual.MarginInit, perpetual.MarginMaint, perpetual.SizeIncrement.Value));
        Assert.Equal((0m, 0m, 1m, 1m, (decimal)contract), (put.MakerFee, put.TakerFee, put.MarginInit, put.MarginMaint, put.SizeIncrement.Value));
    }

    [Fact]
    public void Without_a_usable_put_the_perpetual_covers_everything_until_there_is_one_again()
    {
        BacktestResult missing = new World { Months = 3, Strikes = listed => listed.Month == 2 ? [] : [900m] }.Run();
        BacktestResult scarce = new World { Months = 1, PutsOnOffer = _ => 1m }.Run();

        decimal[] share = [.. Enumerable.Range(1, 3).Select(month => -World.Held(missing, month, m => m == World.Short) / World.Held(missing, month, m => m == World.Coin))];
        Assert.Equal([0.5m, 1m, 0.5m], share.Select(s => decimal.Round(s, 4)));
        Assert.Equal(0m, World.Held(missing, 2, World.IsPut));
        Assert.Equal(World.Held(scarce, 1, m => m == World.Coin), -World.Held(scarce, 1, m => m == World.Short));
        Assert.Equal(0m, World.Held(scarce, 1, World.IsPut));
    }

    [Fact]
    public void Each_of_two_coins_gets_half_the_account_and_puts_of_its_own()
    {
        BacktestResult result = new World { Months = 1, Config = new UmbrellaConfig() }.Run();

        decimal[] owned = [.. new[] { "BTC", "ETH" }.Select(coin => World.Held(result, 1, m => m == Okx.Spot(coin)))];
        Assert.All(owned, coins => Assert.InRange(coins, 48.5m, 49.5m)); // half of 100,000 at 1,000 each, less the put and the fees
        for (int i = 0; i < 2; i++)
        {
            string coin = i == 0 ? "BTC" : "ETH";
            Assert.InRange(World.Held(result, 1, m => World.IsPut(m) && m.Symbol.Value.StartsWith(coin, StringComparison.Ordinal)), (owned[i] / 2m) - 0.051m, (owned[i] / 2m) + 0.051m);
            Assert.InRange((owned[i] / 2m) + World.Held(result, 1, m => m == Okx.Perpetual(coin)), 0m, 0.001m);
        }
    }

    [Fact]
    public void A_put_whose_price_is_from_before_the_roll_is_passed_over_for_the_next_one()
    {
        BacktestResult result = new World
        {
            PutsKnownBefore = TimeSpan.FromHours(8),
            Silent = (market, time) => market.Symbol.Value == "BTC-USD-240329-900-P" && time == World.Start.AddMonths(1),
        }.Run();
        Assert.Equal("BTC-USD-240329-800-P", Assert.Single(result.Fills, f => World.IsPut(f.MarketKey) && f.Side == OrderSide.Buy && f.EventTime > World.At(2)).MarketKey.Symbol.Value);
    }

    [Fact]
    public void A_gain_that_is_still_open_is_no_margin_for_a_larger_short()
    {
        // The coin rises to 1,300 and no put can be bought, so the short should go from half to all of the coins. At 1.6 times leverage the
        // margin set aside leaves room for about half of that. With the open gain counted there would be room for nearly all of it.
        BacktestResult result = new World { Leverage = 1.6m, Price = time => time < World.Start.AddDays(20) ? 1000m : 1300m, Strikes = listed => listed.Month == 2 ? [] : [900m] }.Run();
        Assert.InRange(-World.Held(result, 2, m => m == World.Short) / World.Held(result, 2, m => m == World.Coin), 0.70m, 0.87m);
    }

    [Fact]
    public void A_short_is_raised_only_as_far_as_the_margin_for_it_goes()
    {
        BacktestResult some = new World { Months = 1, Leverage = 1.25m }.Run(), none = new World { Months = 1, Leverage = 1m }.Run();

        // At 1.25 times leverage the coins tie up four fifths of the account and the put a little. What is left carries about a quarter coin.
        Assert.InRange(-World.Held(some, 1, m => m == World.Short) / World.Held(some, 1, m => m == World.Coin), 0.22m, 0.25m);
        Assert.InRange(-World.Held(none, 1, m => m == World.Short), 0m, 0.2m);
        Assert.All(some.Orders.Concat(none.Orders), o => Assert.Equal(OrderStatus.Filled, o.Status));
    }

    [Fact]
    public void Nothing_done_before_a_moment_depends_on_what_happens_after_it()
    {
        DateTimeOffset change = World.Start.AddMonths(2).AddHours(8);
        World Until(DateTimeOffset moment) => new()
        {
            Months = 4,
            Price = time => time < moment ? 1000m + time.DayOfYear : 300m,
            Funding = time => time < moment ? 0.0001m : -0.01m,
            Strikes = listed => listed < moment ? [900m, 950m] : [200m],
        };

        BacktestResult calm = Until(DateTimeOffset.MaxValue).Run(), changed = Until(change).Run();

        FillReportRow[] Before(BacktestResult r) => [.. r.Fills.Where(f => f.EventTime.ToDateTimeOffset() < change)];
        Assert.Equal(3 + 4 + 4, Before(calm).Length);
        Assert.Equal(Before(calm), Before(changed));
        Assert.NotEqual(calm.Fills.Last().LastPx, changed.Fills.Last().LastPx);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(0.5, 0)]
    [InlineData(0, 1)]
    [InlineData(0.7, 0)]
    public void The_other_versions_are_the_same_strategy_with_other_shares(double shorted, double insured)
    {
        BacktestResult result = new World { Config = new UmbrellaConfig { Coins = ["BTC"], ShortShare = (decimal)shorted, InsuredShare = (decimal)insured } }.Run();

        decimal coins = World.Held(result, 2, m => m == World.Coin);
        Assert.InRange((-World.Held(result, 2, m => m == World.Short) / coins) - (decimal)shorted, -0.0001m, 0m);
        Assert.InRange((World.Held(result, 2, World.IsPut) / coins) - (decimal)insured, -0.0001m, 0.0001m);
    }

    [Fact]
    public void The_same_market_gives_the_same_trades_twice()
    {
        World world = new() { Months = 3, Funding = _ => 0.0001m };

        Assert.Equal(world.Run().Fills, world.Run().Fills);
    }

    [Fact]
    public void The_run_stops_rather_than_trade_on_an_old_price_or_go_on_with_a_put_it_cannot_sell()
    {
        DateTimeOffset roll = World.Start.AddMonths(1);
        BacktestResult StopsAtTheRoll(Func<Bytex.Core.Model.Identifiers.MarketKey, bool> silent) => new World { Months = 3, Silent = (market, time) => time == roll && silent(market) }.Run();

        Assert.Empty(StopsAtTheRoll(_ => false).FaultedStrategies);
        Assert.NotEmpty(StopsAtTheRoll(market => market == World.Coin).FaultedStrategies);
        Assert.NotEmpty(StopsAtTheRoll(market => market == World.Short).FaultedStrategies);
        Assert.NotEmpty(StopsAtTheRoll(World.IsPut).FaultedStrategies);
        Assert.NotEmpty(new World { Months = 2, PutsOnOffer = time => time == roll ? 0m : 1000m }.Run().FaultedStrategies);
        Assert.NotEmpty(new World { Months = 3, ChargesOptionFees = false }.Run().FaultedStrategies);
    }

    [Fact]
    public void Settings_that_contradict_each_other_are_refused()
    {
        Assert.Throws<ArgumentException>(() => new Umbrella(new UmbrellaConfig { ShortShare = 0.6m }));
        Assert.Throws<ArgumentException>(() => new Umbrella(new UmbrellaConfig { InsuredShare = -0.1m }));
        Assert.Throws<ArgumentException>(() => new Umbrella(new UmbrellaConfig { Coins = [] }));
        Assert.Throws<ArgumentException>(() => new Umbrella(new UmbrellaConfig { Strike = 0m }));
    }

    [Theory]
    [InlineData("2024-01-01", "2024-02-23")]
    [InlineData("2024-04-01", "2024-05-31")]
    [InlineData("2024-12-01", "2025-01-31")]
    [InlineData("2025-01-01", "2025-02-28")]
    public void Options_end_on_the_last_friday_of_the_next_month(string day, string expiry) =>
        Assert.Equal(DateTimeOffset.Parse(expiry + "T08:00Z", System.Globalization.CultureInfo.InvariantCulture), Okx.Expiry(DateTimeOffset.Parse(day + "T00:00Z", System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void Option_prices_agree_with_the_textbook()
    {
        Assert.Equal(0.9750021, OptionMath.Normal(1.96), 6);
        Assert.Equal(7.965567, OptionMath.PutPrice(100, 100, 1, 20), 5); // at the money the price is 100 * (2 * N(0.1) - 1)
        Assert.Equal(55, OptionMath.Volatility(100, 90, 0.15, OptionMath.PutPrice(100, 90, 0.15, 55))!.Value, 6);
        Assert.Null(OptionMath.Volatility(100, 120, 0.15, 19)); // less than it would pay today
    }

    [Fact]
    public void The_line_through_the_trades_gives_a_large_trade_more_say()
    {
        (double level, double slope) = OptionMath.Line([(-1, 70, 1), (0, 50, 5), (1, 30, 1)]);
        Assert.Equal((50, -20), (Math.Round(level, 9), Math.Round(slope, 9)));

        // Two points at the same place count by weight: (3 * 40 + 1 * 60) / 4 = 45.
        (level, slope) = OptionMath.Line([(0, 40, 3), (0, 60, 1), (1, 35, 2)]);
        Assert.Equal((45, -10), (Math.Round(level, 9), Math.Round(slope, 9)));
    }

    private static string[] Kinds(BacktestResult result, int month) => [.. result.Fills
        .Where(f => f.EventTime >= World.At(month) && f.EventTime < World.At(month, 2))
        .Select(f => World.IsPut(f.MarketKey) ? "put" : f.MarketKey == World.Coin ? "coin" : "short")];
}
