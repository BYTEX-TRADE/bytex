using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Sireadell.ThreeTimesHindsight.Tool;

namespace Sireadell.ThreeTimesHindsight.Tests;

// End to end through the Engine's own backtest. A payment of 0.10 % fills the empty bucket in three.
public sealed class StrategyBacktestTests
{
    private static readonly MarketKey Spot = Coins.SpotKey("BTC");
    private static readonly MarketKey Perp = Coins.PerpKey("BTC");

    [Fact]
    public void A_full_bucket_opens_both_legs_at_one_time_and_an_empty_one_closes_them()
    {
        BacktestResult result = Market.Run(Market.Hours(Market.Rates((5, 0.0010m), (4, -0.0010m), (2, 0m))));

        // The third payment falls at hour 24. Orders go out at 25 and fill at that hour's end, the open of the next candle.
        Assert.Equal(4, result.Fills.Count);
        Assert.All(result.Fills.Take(2), f => Assert.Equal((Market.At(26), 0.28m), (f.EventTime.Value, f.LastQty.Value)));   // 14 % of 100,000 at 50,000
        Assert.Equal(0.28m, Market.Held(result, Spot, Market.At(40)));
        Assert.Equal(-0.28m, Market.Held(result, Perp, Market.At(40)));

        // Payments 6, 7 and 8 empty it, the eighth at hour 64.
        Assert.All(result.Fills.Skip(2), f => Assert.Equal(Market.At(66), f.EventTime.Value));
        Assert.Equal(0m, Market.Held(result, Spot));
        Assert.Equal(0m, Market.Held(result, Perp));
        Assert.All(result.Orders, o => Assert.Equal(OrderStatus.Filled, o.Status));

        // Two payments received, three made, 14 each, and four fees: 2 x 14 and 2 x 7.
        Assert.Equal([14m, 14m, -14m, -14m, -14m], result.Funding.Where(f => f.Amount != 0m).Select(f => f.Amount));
        Assert.Equal(100_000m - 14m - 42m, result.EquityCurves[Currencies.USDT][^1].Equity, 6);
    }

    [Fact]
    public void A_price_that_doubles_or_halves_leaves_the_pair_where_it_was()
    {
        foreach (decimal end in new[] { 25_000m, 100_000m })
        {
            decimal Price(int hour) => hour <= 30 ? 50_000m : Math.Clamp(50_000m + ((end - 50_000m) * (hour - 30) / 60m), Math.Min(end, 50_000m), Math.Max(end, 50_000m));
            BacktestResult result = Market.Run(Market.Hours(Market.Rates((3, 0.0010m), (12, 0m)), Price));
            Assert.Equal(2, result.Fills.Count);
            Assert.Equal(100_000m - 21m, result.EquityCurves[Currencies.USDT][^1].Equity, 6);
            Assert.Empty(result.Liquidations);
        }
    }

    [Fact]
    public void A_leg_that_fills_in_part_is_matched_by_cutting_the_other()
    {
        // At hour 26 the perpetual has little volume, and an order may take only a tenth of it.
        BacktestResult result = Market.Run(Market.Hours(Market.Rates((3, 0.0010m), (4, 0m)), volume: hour => hour == 26 ? 1m : 1_000_000m));

        decimal held = Market.Held(result, Spot);
        Assert.InRange(held, 0.001m, 0.279m);
        Assert.Equal(-held, Market.Held(result, Perp));
        Assert.Contains(result.Fills, f => f.MarketKey == Spot && f.Side == OrderSide.Sell);
    }

    [Fact]
    public void The_brake_closes_the_pair_and_lets_it_back_after_30_days()
    {
        // Half a percent of the position is paid eight times a day, against an always-on pair at a large slot.
        HindsightConfig config = Market.Config() with { Rule = SwitchRule.AlwaysOn, Slot = 0.7m, Brake = 0.02m };
        BacktestResult result = Market.Run(Market.Hours(Market.Rates((9, -0.0050m), (111, 0m))), config);

        FillReportRow closed = result.Fills.First(f => f.MarketKey == Spot && f.Side == OrderSide.Sell);
        FillReportRow back = result.Fills.Last(f => f.MarketKey == Spot);
        Assert.Equal(Market.At((2 * 24) + 2), closed.EventTime.Value);
        Assert.Equal(OrderSide.Buy, back.Side);
        Assert.Equal(Market.At((32 * 24) + 2), back.EventTime.Value);
    }

    [Fact]
    public void A_coin_that_doubles_is_cut_back_only_when_the_limit_is_on()
    {
        List<IData> data = Market.Hours(Market.Rates((3, 0.0010m), (4, 0m)), hour => hour < 30 ? 50_000m : 100_000m);
        Assert.Equal(0.28m, Market.Held(Market.Run(data), Spot));

        // 14 % of an equity of 99,979 at 100,000 is 0.13997, so 0.14003 is too much, and the cut keeps to steps of 0.001.
        BacktestResult limited = Market.Run(data, Market.Config() with { MaxSlot = 0.21m });
        Assert.Equal(0.140m, Market.Held(limited, Spot));
        Assert.Equal(-0.140m, Market.Held(limited, Perp));
    }

    [Fact]
    public void Buy_and_hold_buys_the_coin_once_and_never_shorts()
    {
        BacktestResult result = Market.Run(Market.Hours(Market.Rates((200, -0.0010m))), Market.Config() with { Rule = SwitchRule.CoinOnly });
        Assert.Equal(Spot, Assert.Single(result.Fills).MarketKey);
    }

    [Fact]
    public void Two_coins_keep_equal_legs_through_a_made_up_year_and_no_order_is_refused()
    {
        BacktestResult result = Market.Run(Sample.Data(400, 1), Market.Config("BTC", "ETH"));
        Assert.True(result.Fills.Count > 20);
        foreach (string code in Sample.Codes)
        {
            Assert.Equal(-Market.Held(result, Coins.PerpKey(code)), Market.Held(result, Coins.SpotKey(code)));
        }

        Assert.All(result.Orders, o => Assert.Equal(OrderStatus.Filled, o.Status));
        Assert.Equal(Market.Print(result), Market.Print(Market.Run(Sample.Data(400, 1), Market.Config("BTC", "ETH"))));
    }

    [Fact]
    public void A_restart_with_a_part_filled_bucket_trades_as_the_unbroken_run_does()
    {
        // Cut at hour 20, after two of the three payments that fill the bucket.
        List<IData> data = Market.Hours(Market.Rates((5, 0.0010m), (4, -0.0010m), (2, 0m)));
        IData[] early = [.. data.Where(d => d.EventTime.Value <= Market.At(20))];
        HindsightStrategy before = new(Market.Config());
        using BacktestEngine first = Market.Engine(early, before);
        first.Run();
        IDictionary<string, byte[]> state = before.Save();

        HindsightStrategy after = new(Market.Config());
        using BacktestEngine second = Market.Engine(data.Skip(early.Length), after);
        second.Cache.SaveRuntimeModuleState(after.RuntimeModuleId, state);
        after.Load();
        second.Run();

        string unbroken = Market.Print(Market.Run(data));
        Assert.NotEmpty(unbroken);
        Assert.Equal(unbroken, Market.Print(second.GetResult()));
    }

    [Theory]
    [InlineData(0.0, 0.05)]
    [InlineData(0.14, 0.0)]
    [InlineData(1.0, 0.05)]
    public void Settings_that_make_no_sense_are_refused(double slot, double brake) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new HindsightStrategy(Market.Config() with { Slot = (decimal)slot, Brake = (decimal)brake }));
}
