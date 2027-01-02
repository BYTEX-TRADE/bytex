using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Sireadell.PokerRegret.Tool;

namespace Sireadell.PokerRegret.Tests;

// End to end through the Engine's own backtest. Days 1 and 2 are the first day of the table in RegretBookTests: BTC gains
// 10 % and ETH 5 %, so the shares become 2/3 and 1/3 of the 60,000 that may be in coins.
public sealed class StrategyBacktestTests
{
    private static readonly (decimal, decimal)[] Rise = [(40_000m, 2_000m), (44_000m, 2_100m)];

    private static IEnumerable<FillReportRow> Of(BacktestResult result, bool btc) =>
        result.Fills.Where(f => f.MarketKey == (btc ? Market.Btc.Id : Market.Eth.Id));

    [Fact]
    public void The_first_regrets_are_bought_at_the_next_open_with_a_stop_under_each()
    {
        BacktestResult result = Market.Run(Market.Days([.. Rise, (44_000m, 2_100m)]));

        FillReportRow btc = Assert.Single(Of(result, btc: true));
        Assert.Equal(Market.At(3, 1), btc.EventTime.Value);
        Assert.Equal(44_000m, btc.LastPx.Value);
        Assert.Equal(0.90909m, btc.LastQty.Value);     // 40,000 / 44,000
        FillReportRow eth = Assert.Single(Of(result, btc: false));
        Assert.Equal(9.5238m, eth.LastQty.Value);      // 20,000 / 2,100

        OrderReportRow[] stops = [.. result.Orders.Where(o => o.Type == OrderType.StopMarket)];
        Assert.Equal(2, stops.Length);
        Assert.Contains(stops, s => s.Quantity.Value == 0.90909m && s.TriggerPrice!.Value.Value == 37_400m);
        Assert.Contains(stops, s => s.Quantity.Value == 9.5238m && s.TriggerPrice!.Value.Value == 1_785m);
    }

    [Fact]
    public void A_crash_in_the_candle_of_the_purchase_is_already_covered()
    {
        List<Bar> bars = Market.Days([.. Rise, (30_000m, 1_500m), (30_000m, 1_500m)]);

        BacktestResult result = Market.Run(bars);

        Assert.Equal(4, result.Fills.Count);
        Assert.Equal(0m, Of(result, btc: true).Sum(f => f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value));
        Assert.Contains(result.Fills, f => f.Side == OrderSide.Sell && f.EventTime.Value == Market.At(3, 1) && f.LastPx.Value == 37_400m);
    }

    [Fact]
    public void Both_coins_stopped_on_one_day_stay_out_for_three_closes_and_come_back()
    {
        // Bought in day 3, stopped in day 4. The closes of days 4, 5 and 6 buy nothing, the close of day 7 may.
        BacktestResult result = Market.Run(Market.Days(
            [.. Rise, (44_000m, 2_100m), (30_000m, 1_500m), (36_000m, 1_800m), (43_000m, 2_150m), (51_000m, 2_600m), (51_000m, 2_600m)]));

        FillReportRow[] sales = [.. result.Fills.Where(f => f.Side == OrderSide.Sell)];
        Assert.Equal(2, sales.Length);
        Assert.All(sales, s => Assert.Equal(Market.At(4, 1), s.EventTime.Value));
        Assert.Contains(sales, s => s.LastPx.Value == 37_400m);
        Assert.Contains(sales, s => s.LastPx.Value == 1_785m);

        FillReportRow[] later = [.. result.Fills.Where(f => f.EventTime.Value > Market.At(4, 24))];
        Assert.NotEmpty(later);
        Assert.All(later, f => Assert.Equal(Market.At(8, 1), f.EventTime.Value));
    }

    [Fact]
    public void A_missing_midnight_candle_only_delays_the_order()
    {
        List<Bar> bars = Market.Days([.. Rise, (44_000m, 2_100m)]);
        bars.RemoveAll(b => b.CandleSeries == Market.BtcCandles && b.EventTime.Value == Market.At(2, 24));

        FillReportRow btc = Assert.Single(Of(Market.Run(bars), btc: true));

        Assert.Equal(0.90909m, btc.LastQty.Value);
        Assert.InRange(btc.EventTime.Value, Market.At(3, 1), Market.At(3, 2));
    }

    [Theory]
    [InlineData(HoldingRule.Regret)]
    [InlineData(HoldingRule.NoClip)]
    [InlineData(HoldingRule.ConstantMix)]
    [InlineData(HoldingRule.Trend90)]
    [InlineData(HoldingRule.BuyAndHold)]
    public void On_generated_markets_no_order_is_refused_and_the_account_adds_up(HoldingRule rule)
    {
        foreach (int seed in new[] { 1, 2, 3 })
        {
            List<Bar> bars = Market.Generated(300, seed);
            BacktestResult result = Market.Run(bars, Market.Config(rule));

            Assert.NotEmpty(result.Fills);
            Assert.Empty(result.Orders.Where(o => o.Status is OrderStatus.Denied or OrderStatus.Rejected).Select(o => $"{o.ClientOrderId} {o.Side} {o.Type} {o.Quantity} {o.Status}"));

            SavedFill[] fills = [.. result.Fills.Select(f => new SavedFill(
                f.EventTime.Value, f.MarketKey == Market.Btc.Id ? 0 : 1, f.Side == OrderSide.Buy, f.LastQty.Value, f.LastPx.Value, f.Commission.Amount, false))];
            (IReadOnlyList<Point> points, int inside) = Replay.Walk(
                100_000m, fills, [.. bars.Where(b => b.CandleSeries == Market.BtcCandles)], [.. bars.Where(b => b.CandleSeries == Market.EthCandles)]);
            Assert.Equal(fills.Length, inside);
            Assert.All(points, p => Assert.True(p.BtcShare >= 0m && p.EthShare >= 0m && p.BtcShare + p.EthShare < 0.95m));
            Assert.Equal(result.EquityCurves[Currencies.USDT][^1].Equity, points[^1].Equity, 2);
        }
    }

    [Fact]
    public void Thin_candles_are_sold_into_until_nothing_is_left()
    {
        // The day of the sale trades 1 BTC an hour, and an order may take a tenth of it.
        List<Bar> bars = [.. Market.Days([.. Rise, (44_000m, 2_100m), (44_000m, 2_100m), (39_000m, 1_850m), (39_000m, 1_850m), (39_000m, 1_850m), (39_000m, 1_850m)])
            .Select(b => b.CandleSeries == Market.BtcCandles && b.EventTime.Value > Market.At(5, 24)
                ? Market.Make(Market.Btc, Market.BtcCandles, b.EventTime.Value, b.Open.Value, b.Close.Value, 1m)
                : b)];

        BacktestResult result = Market.Run(bars);

        Assert.DoesNotContain(result.Orders, o => o.Status is OrderStatus.Denied or OrderStatus.Rejected);
        Assert.Contains(Of(result, btc: true), f => f.Side == OrderSide.Sell);
        Assert.True(Of(result, btc: true).Sum(f => f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value) >= 0m);
    }

    [Fact]
    public void Two_runs_of_the_same_candles_fill_the_same_way()
    {
        List<Bar> bars = Market.Generated(200, 5);
        string first = Market.Print(Market.Run(bars));

        Assert.NotEmpty(first);
        Assert.Equal(first, Market.Print(Market.Run(bars)));
    }

    [Fact]
    public void A_restart_before_the_first_purchase_buys_what_the_unbroken_run_buys()
    {
        List<Bar> bars = Market.Days([.. Rise, (44_000m, 2_100m)]);
        int cut = (24 + 12) * 2;
        PokerRegretStrategy before = new(Market.Config());
        using BacktestEngine first = Market.Engine(bars.Take(cut), before);
        first.Run();
        IDictionary<string, byte[]> state = before.Save();

        PokerRegretStrategy after = new(Market.Config());
        using BacktestEngine second = Market.Engine(bars.Skip(cut), after);
        second.Cache.SaveRuntimeModuleState(after.RuntimeModuleId, state);
        after.Load();
        second.Run();

        string unbroken = Market.Print(Market.Run(bars));
        Assert.NotEmpty(unbroken);
        Assert.Equal(unbroken, Market.Print(second.GetResult()));
    }

    [Fact]
    public void Settings_that_make_no_sense_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PokerRegretStrategy(Market.Config() with { MaxInvested = 1m }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PokerRegretStrategy(Market.Config() with { StopFraction = 0m }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PokerRegretStrategy(Market.Config() with { BrakeDays = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PokerRegretStrategy(Market.Config() with { Rule = HoldingRule.ConstantMix }));
    }
}
