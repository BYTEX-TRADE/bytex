using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Sireadell.PaidToWait.Tool;

namespace Sireadell.PaidToWait.Tests;

// End to end through the Engine's own backtest, with 10 bitcoins. Orders go out a second after midnight and fill at the
// open of the next candle, which the Engine stamps at that candle's end, one hour later.
public sealed class StrategyBacktestTests
{
    [Fact]
    public void A_falling_trend_sells_one_future_for_all_the_coins_and_a_rising_one_buys_it_back()
    {
        // Out at the end of day 5 (midnight of day 5), in again two days later.
        BacktestResult result = Market.Run(Market.Hours(12, Market.Days("uuuudduuuuuu")));

        Assert.Equal(2, result.Fills.Count);
        FillReportRow sale = result.Fills[0];
        Assert.Equal((Market.June.Id, OrderSide.Sell, Market.At(5, 1)), (sale.MarketKey, sale.Side, sale.EventTime.Value));

        // Spot is 40,000 x 1.01^4 x 0.99 = 41,207.92. June has 113 days left at midnight, 10 % a year: 42,499.1 by its last close.
        decimal close = Market.June.MakePrice(41_207.919m * (1m + (0.10m * (117m + (8m / 24m) - 5m) / 365m))).Value;
        Assert.Equal(Math.Floor(10m * close * 0.999m / 100m), sale.LastQty.Value);
        Assert.Equal((OrderSide.Buy, sale.LastQty, Market.At(7, 1)), (result.Fills[1].Side, result.Fills[1].LastQty, result.Fills[1].EventTime.Value));
        Assert.All(result.Orders, o => Assert.Equal(OrderStatus.Filled, o.Status));

        // The account by hand: 10 coins, the short's gain, and two fees of 0.05 %.
        decimal n = sale.LastQty.Value * 100m, f0 = sale.LastPx.Value, f1 = result.Fills[1].LastPx.Value;
        decimal hand = 10m + (n * ((1m / f1) - (1m / f0))) - (0.0005m * n * ((1m / f0) + (1m / f1)));
        Assert.Equal(hand, result.EquityCurves[Currencies.BTC][^1].Equity, 7);
    }

    [Theory]
    [InlineData(100.0, 30)]
    [InlineData(0.01, 30)]
    [InlineData(100.0, 1)]     // a hundredfold in one hour
    [InlineData(0.01, 1)]
    public void No_price_moves_the_hedged_dollars_or_brings_a_forced_sale(double times, int hours)
    {
        // Out from day 5. In the middle of day 6 the price goes to 100 times or a hundredth of itself.
        Func<int, decimal> calm = Market.Days("uuuudd");
        int start = (6 * 24) + 6;
        decimal Price(int hour) => hour <= start ? calm(hour) : calm(start) * (decimal)Math.Pow(times, Math.Min(1.0, (hour - start) / (double)hours));

        // Before the next midnight, so that the trend has no say.
        List<IData> data = [.. Market.Hours(8, Price).Where(d => d.EventTime.Value < Market.At(8))];
        BacktestResult result = Market.Run(data, Market.Config() with { TrendDays = 4, SignalLagDays = 1 });

        Assert.Empty(result.Liquidations);
        Assert.Equal(OrderSide.Sell, result.Fills[0].Side);
        decimal ticket = 0m;
        Dictionary<long, decimal> june = data.OfType<Bar>().Where(b => b.CandleSeries.MarketKey == Market.June.Id).ToDictionary(b => b.EventTime.Value, b => b.Close.Value);
        int seen = 0;
        foreach (EquityPoint point in result.EquityCurves[Currencies.BTC].Where(p => p.Timestamp.Value >= result.Fills[0].EventTime.Value))
        {
            ticket = -Market.Held(result, Market.June, point.Timestamp.Value) * 100m;
            // Above the ticket only by the 0.1 % and the broken contract that were not sold: at a hundredfold they are worth 7 %.
            Assert.InRange(point.Equity * june[point.Timestamp.Value] / ticket, 0.9999m, times > 1 ? 1.1m : 1.002m);
            seen++;
        }

        Assert.True(seen > 24);
    }

    [Fact]
    public void On_the_day_of_delivery_the_old_future_goes_and_the_next_one_comes_at_one_open()
    {
        // Out from day 5 on. June does not trade before day 20, so March is sold, with 22 days left for want of a better one.
        BacktestResult result = Market.Run(Market.Hours(30, Market.Days("uuuu" + new string('d', 26)), (f, hour) => f == Market.June && hour < 20 * 24 ? null : 1_000_000m));

        Assert.Equal([Market.March.Id, Market.March.Id, Market.June.Id], result.Fills.Take(3).Select(f => f.MarketKey));
        Assert.Equal(Market.At(5, 1), result.Fills[0].EventTime.Value);
        Assert.All(result.Fills.Skip(1).Take(2), f => Assert.Equal(Market.At(26, 1), f.EventTime.Value));   // 27 March, 00:00 to 01:00
        Assert.Equal(0m, Market.Held(result, Market.March));
        Assert.Equal(3, result.Fills.Count);

        // Eight hours before March is delivered, and the dollars go on: the new ticket is the old one plus June's 10 % a year for 91 days, less two fees.
        decimal old = result.Fills[0].LastQty.Value, next = result.Fills[2].LastQty.Value;
        Assert.InRange(next / old, 1.023m, 1.026m);
    }

    [Fact]
    public void Without_a_next_future_the_old_one_is_kept_until_two_hours_before_delivery_and_the_next_is_sold_when_it_comes()
    {
        // June has no trade before day 27.
        BacktestResult result = Market.Run(Market.Hours(30, Market.Days("uuuu" + new string('d', 26)), (f, hour) => f == Market.June && hour <= 27 * 24 ? 0m : 1_000_000m));

        FillReportRow back = Assert.Single(result.Fills, f => f.MarketKey == Market.March.Id && f.Side == OrderSide.Buy);
        Assert.Equal(Market.At(26, 7), back.EventTime.Value);     // sent at 06:00, delivery is at 08:00
        FillReportRow next = result.Fills.First(f => f.MarketKey == Market.June.Id);
        Assert.Equal(Market.At(27, 2), next.EventTime.Value);     // the first candle with a trade ends at 01:00
    }

    [Fact]
    public void An_old_future_that_nobody_sells_back_before_delivery_does_not_stop_the_next_one()
    {
        // March has no more candles from the day of the switch on. The Engine keeps the short open at its last price, which is what delivery pays.
        BacktestResult result = Market.Run(Market.Hours(30, Market.Days("uuuu" + new string('d', 26)), (f, hour) =>
            f == Market.June && hour < 20 * 24 ? null : f == Market.March && hour > 26 * 24 ? null : 1_000_000m));
        Assert.Equal([Market.March.Id, Market.June.Id], result.Fills.Select(f => f.MarketKey));
        Assert.All(result.Fills, f => Assert.Equal(OrderSide.Sell, f.Side));

        // The coins that March earned are under June's hedge.
        decimal june = Market.Hours(30, Market.Days("uuuu" + new string('d', 26))).OfType<Bar>().Last(b => b.CandleSeries.MarketKey == Market.June.Id).Close.Value;
        Assert.InRange(result.Fills[1].LastQty.Value * 100m / (result.EquityCurves[Currencies.BTC][^1].Equity * june), 0.995m, 1.001m);
    }

    [Fact]
    public void A_future_with_few_days_left_is_sold_only_for_want_of_another()
    {
        // March pays the same yearly premium and has under 30 days left on day 5, so June it is. Without June it is March.
        Assert.Equal(Market.June.Id, Market.Run(Market.Hours(8, Market.Days("uuuudddd"))).Fills[0].MarketKey);
        Assert.Equal(Market.March.Id, Market.Run(Market.Hours(8, Market.Days("uuuudddd"), null, Market.March)).Fills[0].MarketKey);
    }

    [Fact]
    public void The_best_yearly_premium_wins_and_a_future_that_did_not_trade_is_passed_over()
    {
        // September costs 10 % a year like June, plus 2 % at once.
        List<IData> data = [.. Market.Hours(8, Market.Days("uuuudddd"), null, Market.June, Market.September).Select(d =>
            d is Bar b && b.CandleSeries.MarketKey == Market.September.Id
                ? (IData)Sample.Candle(Market.September, b.EventTime.Value, b.Open.Value * 1.02m, b.Close.Value * 1.02m, b.Volume.Value) : d)];
        Assert.Equal(Market.September.Id, Market.Run(data).Fills[0].MarketKey);

        IData[] quiet = [.. data.Select(d => d is Bar b && b.CandleSeries.MarketKey == Market.September.Id
            ? (IData)Sample.Candle(Market.September, b.EventTime.Value, b.Open.Value, b.Close.Value, b.EventTime.Value == Market.At(5) ? 0m : 1_000m) : d)];
        Assert.Equal(Market.June.Id, Market.Run(quiet).Fills[0].MarketKey);

        // Its last candle is four hours old.
        IData[] old = [.. data.Where(d => !(d is Bar b && b.CandleSeries.MarketKey == Market.September.Id && b.EventTime.Value > Market.At(4, 20) && b.EventTime.Value <= Market.At(5)))];
        Assert.Equal(Market.June.Id, Market.Run(old).Fills[0].MarketKey);
    }

    [Fact]
    public void A_thin_future_is_sold_hour_after_hour_until_the_hedge_is_whole()
    {
        // An order may take a tenth of a candle's volume: 100 contracts an hour, of about 4,240.
        BacktestResult result = Market.Run(Market.Hours(8, Market.Days("uuuudddd"), (_, _) => 1_000m));
        Assert.All(result.Fills, f => Assert.Equal(OrderSide.Sell, f.Side));
        Assert.Equal(100m, result.Fills[0].LastQty.Value);
        Assert.Equal(-1_000m, Market.Held(result, Market.June, Market.At(5, 10)));
        decimal last = -Market.Held(result, Market.June);
        decimal account = result.EquityCurves[Currencies.BTC][^1].Equity * Market.Hours(8, Market.Days("uuuudddd")).OfType<Bar>().Last(b => b.CandleSeries.MarketKey == Market.June.Id).Close.Value;
        Assert.InRange(last * 100m / account, 0.99m, 1m);
    }

    [Fact]
    public void A_trend_that_turns_on_the_day_of_delivery_makes_one_trade_and_not_two()
    {
        // Up at midnight of 27 March: March is bought back and nothing is sold.
        Func<Instrument, int, decimal?> juneFrom20 = (f, hour) => f == Market.June && hour < 20 * 24 ? null : 1_000_000m;
        string down = "uuuu" + new string('d', 20);
        BacktestResult up = Market.Run(Market.Hours(30, Market.Days(down + "uuuuuu"), juneFrom20));
        FillReportRow[] after = [.. up.Fills.Where(f => f.EventTime.Value > Market.At(20))];
        FillReportRow back = Assert.Single(after);
        Assert.Equal((Market.March.Id, OrderSide.Buy), (back.MarketKey, back.Side));

        // Up one day after the switch: June, sold a day before, is bought back whole.
        BacktestResult next = Market.Run(Market.Hours(32, Market.Days(down + "dduuuuuu"), juneFrom20));
        Assert.Equal([Market.At(26, 1), Market.At(27, 1)], next.Fills.Where(f => f.MarketKey == Market.June.Id).Select(f => f.EventTime.Value));
        Assert.Equal(0m, Market.Held(next, Market.June));
        Assert.Equal(0m, Market.Held(next, Market.March));

        // Down at midnight of 27 March: June is sold, and March, with eight hours to live, is not touched.
        BacktestResult late = Market.Run(Market.Hours(30, Market.Days(new string('u', 25) + "ddddd")));
        Assert.Equal((Market.June.Id, OrderSide.Sell), (Assert.Single(late.Fills).MarketKey, late.Fills[0].Side));
    }

    [Fact]
    public void A_trend_that_turns_while_a_thin_switch_is_still_filling_leaves_nothing_behind()
    {
        // From the switch on, June fills 50 contracts an hour. A day later the trend is up.
        BacktestResult result = Market.Run(Market.Hours(38, Market.Days("uuuu" + new string('d', 22) + new string('u', 12)), (f, hour) =>
            f == Market.June && hour < 20 * 24 ? null : hour > 26 * 24 && f == Market.June ? 500m : 1_000_000m));
        Assert.True(Market.Held(result, Market.June, Market.At(27, 1)) < 0m);
        Assert.Contains(result.Fills, f => f.MarketKey == Market.June.Id && f.Side == OrderSide.Buy);
        Assert.Equal(0m, Market.Held(result, Market.June));
        Assert.Equal(0m, Market.Held(result, Market.March));

        // It is never long, and never short of more than the coins are worth.
        decimal june = 0m;
        foreach (FillReportRow fill in result.Fills.Where(f => f.MarketKey == Market.June.Id))
        {
            june += fill.Side == OrderSide.Buy ? fill.LastQty.Value : -fill.LastQty.Value;
            Assert.InRange(june, -5_000m, 0m);
        }
    }

    [Fact]
    public void Waiting_in_usdt_sells_the_coins_and_spends_all_the_money_again()
    {
        BacktestResult result = Market.Run(Market.Hours(12, Market.Days("uuuudduuuuuu")), Market.Config(WaitingPlace.Usdt));
        Assert.All(result.Fills, f => Assert.Equal(Market.Spot.Id, f.MarketKey));
        Assert.Equal([(OrderSide.Buy, Market.At(3)), (OrderSide.Sell, Market.At(5, 1)), (OrderSide.Buy, Market.At(7, 1))], result.Fills.Select(f => (f.Side, f.EventTime.Value)).Distinct());
        Assert.Equal(10m, Market.Held(result, Market.Spot, Market.At(5)));
        Assert.Equal(0m, Market.Held(result, Market.Spot, Market.At(6)));

        // 10 coins sold at one price and bought at another: two fees of 0.1 % and 0.2 % kept back.
        decimal sold = result.Fills.First(f => f.Side == OrderSide.Sell).LastPx.Value, bought = result.Fills[^1].LastPx.Value;
        Assert.Equal(10m * sold * 0.999m * 0.998m / bought, Market.Held(result, Market.Spot), 3);
        Assert.All(result.Orders, o => Assert.Equal(OrderStatus.Filled, o.Status));
    }

    [Fact]
    public void Waiting_in_the_perpetual_puts_received_funding_under_the_hedge_too()
    {
        // 0.5 % every eight hours, far more than any market pays, so that a few days show it.
        List<IData> data = Market.Hours(12, Market.Days("uuuudddddddd"), null, Market.Perp);
        data.AddRange(Enumerable.Range(1, 35).Select(i => new FundingRateUpdate(Market.Perp.Id, 0.005m, null, new UnixNanos(Market.At(0, i * 8)), new UnixNanos(Market.At(0, i * 8)))));
        BacktestResult result = Market.Run([.. data.OrderBy(d => d.EventTime.Value).ThenBy(d => d is FundingRateUpdate)], Market.Config(WaitingPlace.Perpetual));

        Assert.True(result.Fills.Count > 10);
        Assert.All(result.Fills, f => Assert.Equal((Market.Perp.Id, OrderSide.Sell), (f.MarketKey, f.Side)));
        Assert.True(result.Funding.All(f => f.Amount > 0m));
        decimal price = data.OfType<Bar>().Last(b => b.CandleSeries.MarketKey == Market.Perp.Id).Close.Value;
        Assert.InRange(-Market.Held(result, Market.Perp) * 100m / (result.EquityCurves[Currencies.BTC][^1].Equity * price), 0.99m, 1m);
    }

    [Fact]
    public void Holding_never_trades()
    {
        BacktestResult result = Market.Run(Market.Hours(12, Market.Days("uuuudddddddd")), Market.Config(WaitingPlace.Coin));
        Assert.Empty(result.Orders);
        Assert.Equal(10m, result.EquityCurves[Currencies.BTC][^1].Equity);
    }

    [Fact]
    public void The_controls_act_later_or_on_an_older_answer()
    {
        List<IData> data = Market.Hours(12, Market.Days("uuuudduuuuuu"));
        Assert.Equal([Market.At(5, 2), Market.At(7, 2)], Market.Run(data, Market.Config() with { DelayHours = 1 }).Fills.Select(f => f.EventTime.Value));
        Assert.Equal([Market.At(8, 1), Market.At(10, 1)], Market.Run(data, Market.Config() with { SignalLagDays = 3 }).Fills.Select(f => f.EventTime.Value));
    }

    [Fact]
    public void Nothing_is_sent_before_the_first_day()
    {
        BacktestResult result = Market.Run(Market.Hours(12, Market.Days("uuuddddddddd")), Market.Config() with { TradeFrom = Market.First.AddDays(8) });
        Assert.Equal(Market.At(8, 1), result.Fills[0].EventTime.Value);
    }

    [Fact]
    public void A_made_up_history_of_two_coins_gives_the_same_trades_twice()
    {
        Instrument[] instruments = [.. Markets.Main.SelectMany(c => Sample.Futures(c, 500).Prepend<Instrument>(Markets.Spot(c)))];
        PaidToWaitConfig config = Market.Config() with { Coins = ["BTC", "ETH"], TrendDays = 50, TradeFrom = Sample.Start.AddDays(60) };
        string Once()
        {
            using BacktestEngine engine = Market.Engine(Sample.Data(500, 1).Cast<IData>(), new PaidToWaitStrategy(config), instruments, false, null, new Money(1m, Currencies.BTC), new Money(20m, Currencies.ETH));
            engine.Run();
            BacktestResult result = engine.GetResult();
            Assert.Empty(result.FaultedStrategies);
            Assert.Empty(result.Liquidations);
            Assert.All(result.Orders, o => Assert.Equal(OrderStatus.Filled, o.Status));
            return Market.Print(result);
        }

        string first = Once();
        Assert.True(first.Split('|').Length > 20);
        Assert.Equal(first, Once());
    }

    [Theory]
    [InlineData(4, 12)]    // before the first sale
    [InlineData(6, 5)]     // with a future sold
    public void A_restart_trades_as_the_unbroken_run_does(int day, int hour)
    {
        List<IData> data = Market.Hours(12, Market.Days("uuuudddduuuu"));
        string unbroken = Market.Print(Market.Run(data));
        IData[] early = [.. data.Where(d => d.EventTime.Value <= Market.At(day, hour))];

        PaidToWaitStrategy before = new(Market.Config());
        using BacktestEngine first = Market.Engine(early, before);
        first.Run();
        IDictionary<string, byte[]> state = before.Save();
        string done = Market.Print(first.GetResult());

        // The second engine begins with an empty book, so only what the strategy knows is compared: the side, the size and the hour.
        PaidToWaitStrategy after = new(Market.Config());
        using BacktestEngine second = Market.Engine(data.Skip(early.Length), after);
        second.Cache.SaveRuntimeModuleState(after.RuntimeModuleId, state);
        after.Load();
        second.Run();
        string rest = Market.Print(second.GetResult());
        if (done.Length == 0)
        {
            Assert.Equal(unbroken, rest);
        }
        else
        {
            Order order = second.Cache.Orders().MinBy(o => o.CreatedTime.Value)!;
            Assert.Equal((OrderSide.Buy, true, Market.Run(data).Fills[0].LastQty), (order.Side, order.IsReduceOnly, order.Quantity));
        }
    }

    [Theory]
    [InlineData(1, 30, 0.001, 0.0025, 0)]
    [InlineData(200, 1, 0.001, 0.0025, 0)]
    [InlineData(200, 30, -0.1, 0.0025, 0)]
    [InlineData(200, 30, 0.001, 0.0, 0)]
    [InlineData(200, 30, 0.001, 0.0025, 8)]
    public void Settings_that_make_no_sense_are_refused(int trend, int days, double cushion, double band, int delay) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new PaidToWaitStrategy(Market.Config() with { TrendDays = trend, MinDays = days, Cushion = (decimal)cushion, Band = (decimal)band, DelayHours = delay }));

    [Fact]
    public void The_usdt_control_needs_to_know_its_first_coins() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new PaidToWaitStrategy(Market.Config(WaitingPlace.Usdt) with { StartCoins = [] }));
}
