using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace HomemadeCalls.Tests;

/// <summary>
/// The strategy run through the engine on prices made for the purpose; see <see cref="World"/> for the numbers. A ticket
/// is struck at 100 and wants 0.04 coins for every USDT above that.
/// </summary>
public class HomemadeCallTests
{
    [Fact]
    public void It_buys_what_the_payoff_calls_for_once_the_price_is_a_step_away()
    {
        // 110 is less than a step (11.09) from the strike; 120 is not, and calls for 0.04 x 20 coins.
        BacktestResult result = World.Run(World.Config(), 110m, 120m, 125m);

        Assert.Equal("Buy 0.8 @ 120", result.Tape()[0]);
    }

    [Fact]
    public void A_fall_costs_a_ticket_nothing()
    {
        // Down to 20 and back without a trade, and the ticket still buys at 120 what it would have bought at once.
        BacktestResult result = World.Run(World.Config(), 80m, 60m, 40m, 20m, 40m, 60m, 80m, 100m, 120m, 120m);

        Assert.Equal(["Buy 0.8 @ 120", "Sell 0.8 @ 120"], result.Tape());
    }

    [Fact]
    public void It_sells_on_the_way_down_what_it_bought_on_the_way_up()
    {
        // 0.04 x 40 = 1.6 coins at 140; 0.8 of them go at 120, the rest at 90, and lower prices change nothing.
        BacktestResult result = World.Run(World.Config(), 140m, 120m, 90m, 70m, 50m);

        Assert.Equal(["Buy 1.6 @ 140", "Sell 0.8 @ 120", "Sell 0.8 @ 90"], result.Tape());
    }

    [Fact]
    public void After_a_fall_the_step_is_measured_from_the_lower_price()
    {
        // 105 is only 5 above the strike, but it is 25 above 80, where the ticket was last put right.
        BacktestResult result = World.Run(World.Config(), 80m, 105m, 105m);

        Assert.Equal(["Buy 0.2 @ 105", "Sell 0.2 @ 105"], result.Tape());
    }

    [Fact]
    public void It_never_holds_more_than_its_most_value()
    {
        // 100 USDT at a strike of 100 is one coin, although a price of 150 calls for two.
        BacktestResult result = World.Run(World.Config() with { MostValue = 100m }, 150m);

        Assert.Equal("Buy 1 @ 150", result.Tape()[0]);
    }

    [Fact]
    public void A_ticket_ends_when_its_premium_reaches_the_budget()
    {
        // Each trip to 150 and back costs 0.04 x 50 x 50 = 100. The fifth leg takes the premium to 250, past 246, so the
        // ticket is over: the swings that follow are not its business.
        BacktestResult result = World.Run(World.Config(), 150m, 100m, 150m, 100m, 150m, 100m, 150m, 100m);

        Assert.Equal(["Buy 2 @ 150", "Sell 2 @ 100", "Buy 2 @ 150", "Sell 2 @ 100"], result.Tape());
    }

    [Fact]
    public void A_ticket_that_runs_out_sells_what_it_holds_and_one_candle_can_take_more_than_the_budget()
    {
        // 100 lost on the first trip, then 2 coins bought at 150 fall to 40 within the hour: 100 + 2 x 110 = 320.
        BacktestResult result = World.Run(World.Config(), 150m, 100m, 150m, 40m, 150m, 150m);

        Assert.Equal(["Buy 2 @ 150", "Sell 2 @ 100", "Buy 2 @ 150", "Sell 2 @ 40"], result.Tape());
        Assert.Equal(-320m, result.Currencies.Single(c => c.Currency == Currencies.USDT).TotalPnl);
    }

    [Fact]
    public void A_ticket_that_has_run_out_goes_on_selling_until_it_is_sold()
    {
        // 100 lost on the first trip. At 76 the 2 coins bought at 150 make it 248, past 246, but nobody buys them. An hour
        // later the premium is back at 150 and the ticket is still over.
        BacktestResult result = World.Run(World.Config(),
            [(150m, 1_000m), (100m, 1_000m), (150m, 1_000m), (76m, 0m), (150m, 1_000m), (155m, 1_000m)]);

        Assert.Equal(["Buy 2 @ 150", "Sell 2 @ 100", "Buy 2 @ 150", "Sell 2 @ 150"], result.Tape());
    }

    [Fact]
    public void Fees_count_toward_the_budget()
    {
        // At a tenth of the value per trade the first trip costs 100 + 30 + 20. Bought again at 150 for 300 + 30, the
        // premium at 140 is 32 - (280 - 480) = 232, and leaving would cost 28 more: 260 is past 246. Free of fees the
        // same premium is 152 and a move of 10 is less than a step, so nothing would happen at 140.
        (decimal, decimal)[] closes = [(150m, 1_000m), (100m, 1_000m), (150m, 1_000m), (140m, 1_000m), (140m, 1_000m)];

        Assert.Equal(OrderType.Limit, World.Run(World.Config(), closes, new PercentFeeModel(0.1m)).Orders[3].Type); // the ticket's own sale
        Assert.Equal(OrderType.Market, World.Run(World.Config(), closes).Orders[3].Type); // sold only by the stop
    }

    [Fact]
    public void A_fee_taken_out_of_the_coins_counts_toward_the_budget_too()
    {
        // Binance charges a spot buyer this way. Of every 2 coins bought 1.7 arrive: the first trip costs 300 - 170, and
        // at 140 the premium is 32 + 130 + 300 - 1.7 x 140 = 224, with some 40 more to leave.
        (decimal, decimal)[] closes = [(150m, 1_000m), (100m, 1_000m), (150m, 1_000m), (140m, 1_000m), (140m, 1_000m)];

        BacktestResult result = World.Run(World.Config(), closes, new BuyersPayInCoins(0.15m));

        Assert.Equal(["Buy 2 @ 150", "Sell 1.7 @ 100", "Buy 2 @ 150", "Sell 1.7 @ 140"], result.Tape());
        Assert.Equal(OrderType.Limit, result.Orders[3].Type); // the ticket's own sale, not the stop's
    }

    [Fact]
    public void Coins_too_few_to_sell_do_not_keep_a_ticket_alive()
    {
        // The fee leaves 0.799992 coins and the venue trades in steps of 0.00001.
        (decimal, decimal)[] closes = [.. Enumerable.Repeat((120m, 1_000m), 23), (121m, 1_000m), (122m, 1_000m)];

        BacktestResult result = World.Run(World.Config(), closes, new BuyersPayInCoins(0.00001m));

        Assert.Equal(["Buy 0.8 @ 120", "Sell 0.79999 @ 121"], result.Tape());
        Assert.Equal(2, result.TotalOrders);
        Assert.Empty(result.FaultedStrategies);
    }

    [Fact]
    public void A_ticket_is_sold_when_its_days_are_over()
    {
        // Struck on Monday at 00:00 to last one day, so the 24th close after it is the last.
        decimal[] closes = [.. Enumerable.Repeat(120m, 23), 121m, 122m, 123m];

        Assert.Equal(["Buy 0.8 @ 120", "Sell 0.8 @ 121"], World.Run(World.Config(), closes).Tape());
    }

    [Fact]
    public void A_new_ticket_is_struck_every_monday_and_each_keeps_its_own_account()
    {
        // Two weeks to live: the second ticket is struck at 120, a week after the first at 100.
        decimal[] closes = [.. Enumerable.Repeat(120m, 7 * 24), 180m];

        BacktestResult result = World.Run(World.Config(days: 14), closes);

        string[] names = [.. result.Orders.Select(o => o.ClientOrderId.Value)];
        Assert.Equal(["BTCUSDT-240108-1", "BTCUSDT-240108-2", "BTCUSDT-240115-1"], names[..3]);
        Assert.Equal(3.2m, result.Orders[0].FilledQuantity.Value + result.Orders[1].FilledQuantity.Value); // 0.04 x 80
    }

    [Fact]
    public void An_order_that_finds_no_seller_is_tried_again_an_hour_later()
    {
        // No volume in the first hour at 120, then a tenth of 4 coins, then enough for the rest.
        (decimal, decimal)[] closes = [(120m, 0m), (120m, 4m), (120m, 1_000m), (120m, 1_000m)];

        string[] trades = World.Run(World.Config(), closes).Tape();

        Assert.Equal(["Buy 0.4 @ 120", "Buy 0.4 @ 120", "Sell 0.8 @ 120"], trades);
    }

    [Fact]
    public void It_waits_for_an_order_that_is_still_on_its_way()
    {
        // An order takes an hour and a half to arrive, so the next close comes before its answer.
        BacktestResult result = World.Run(World.Config(), Enumerable.Repeat((120m, 1_000m), 5), latency: TimeSpan.FromMinutes(90));

        Assert.Equal(["Buy 0.8 @ 120"], result.Tape().Where(trade => trade.StartsWith("Buy", StringComparison.Ordinal)));
    }

    [Fact]
    public void Orders_below_the_smallest_size_wait()
    {
        // 0.8 coins at 120 are worth 96 USDT; 1 coin at 125 is worth 125.
        BacktestResult result = World.Run(World.Config() with { SmallestOrder = 100m }, 120m, 125m);

        Assert.Equal("Buy 1 @ 125", result.Tape()[0]);
    }

    [Fact]
    public void A_change_too_small_to_trade_waits_until_it_is_large_enough()
    {
        // 1 coin at 125. At 137 the 0.48 it lacks are worth 66 USDT, at 141 the 0.64 it lacks are worth 90.24.
        BacktestResult result = World.Run(World.Config() with { SmallestOrder = 90m }, 125m, 137m, 141m, 141m);

        Assert.Equal(["Buy 1 @ 125", "Buy 0.64 @ 141", "Sell 1.64 @ 141"], result.Tape());
    }

    [Fact]
    public void A_holding_worth_less_than_the_smallest_order_is_sold_altogether()
    {
        // 105 calls for 0.2 coins, worth 21 USDT.
        BacktestResult result = World.Run(World.Config() with { SmallestOrder = 30m }, 120m, 105m, 105m);

        Assert.Equal(["Buy 0.8 @ 120", "Sell 0.8 @ 105"], result.Tape());
    }

    [Fact]
    public void A_stop_sells_everything()
    {
        BacktestResult result = World.Run(World.Config(), 120m, 120m);

        Assert.Equal(["Buy 0.8 @ 120", "Sell 0.8 @ 120"], result.Tape());
        Assert.Equal(0, result.Trades.OpenPositions);
    }

    [Fact]
    public void A_stop_leaves_coins_too_few_to_sell()
    {
        // The fee leaves 0.799992 coins, 0.79999 are sold at 90, and what remains is less than one step of 0.00001.
        BacktestResult result = World.Run(World.Config(), [(120m, 1_000m), (90m, 1_000m), (90m, 1_000m)], new BuyersPayInCoins(0.00001m));

        Assert.Equal(["Buy 0.8 @ 120", "Sell 0.79999 @ 90"], result.Tape());
        Assert.Equal(2, result.TotalOrders);
        Assert.Empty(result.FaultedStrategies);
    }

    private sealed class BuyersPayInCoins(decimal rate) : FeeModel
    {
        public override Money Commission(Instrument instrument, Order order, Quantity lastQty, Price lastPx, LiquiditySide liquiditySide) =>
            order.Side == OrderSide.Buy ? new Money(lastQty.Value * rate, Currencies.BTC) : new Money(0m, Currencies.USDT);
    }
}
