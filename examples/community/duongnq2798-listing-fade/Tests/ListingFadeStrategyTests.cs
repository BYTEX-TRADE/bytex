using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace ListingFade.Tests;

/// <summary>The strategy inside the engine. A listing added at hour 34 is due at hour 120: three complete days after 2 January.</summary>
public sealed class ListingFadeStrategyTests
{
    private const int Listed = 34;
    private const int Due = 120;
    private const int Term = Due + (30 * 24);

    [Fact]
    public void Sells_at_the_due_close_hedges_the_same_notional_and_leaves_after_thirty_days()
    {
        BacktestResult result = new Market(40).Add("AAAUSDT-PERP", Listed, 1m).Run();

        Assert.Collection(
            result.Fills,
            f => AssertFill(f, "AAAUSDT-PERP", OrderSide.Sell, 2_000m, 1m, Due),
            f => AssertFill(f, Market.Hedge, OrderSide.Buy, 0.040m, Market.HedgePrice, Due),
            f => AssertFill(f, "AAAUSDT-PERP", OrderSide.Buy, 2_000m, 1m, Term),
            f => AssertFill(f, Market.Hedge, OrderSide.Sell, 0.040m, Market.HedgePrice, Term));
        Assert.Equal(-4m * 2_000m * Market.Fee, result.Currencies.Single().TotalPnl);
    }

    [Theory]
    [InlineData(Due)]
    [InlineData(Due + 200)]
    [InlineData(Term)]
    public void Prices_after_a_candle_cannot_change_what_was_done_by_its_close(int known)
    {
        // Same past, three futures. Anything read ahead of time would show up as a different fill at or before `known`.
        List<string> flat = FillsUpTo(known, 1m);
        Assert.NotEmpty(flat);
        Assert.Equal(flat, FillsUpTo(known, 0.2m));
        Assert.Equal(flat, FillsUpTo(known, 3m));
    }

    [Fact]
    public void The_stop_already_rests_in_the_first_candle_after_the_entry_and_fills_at_its_trigger()
    {
        BacktestResult result = new Market(40).Add("AAAUSDT-PERP", Listed, 1m, h => h == Due + 1 ? (1m, 1.7m, 1m, 1.2m) : (1m, 1m, 1m, 1m)).Run();

        AssertFill(result.Fills[2], "AAAUSDT-PERP", OrderSide.Buy, 2_000m, 1.5m, Due + 1);
        AssertFill(result.Fills[3], Market.Hedge, OrderSide.Sell, 0.040m, Market.HedgePrice, Due + 1);
        Assert.Equal(4, result.Fills.Count);
        Assert.Equal("stop", result.Positions.Single(p => p.MarketKey == Market.Key("AAAUSDT-PERP")).ExitReason);
    }

    [Fact]
    public void A_gap_through_the_stop_fills_at_the_worse_open()
    {
        BacktestResult result = new Market(40).Add("AAAUSDT-PERP", Listed, 1m, h => h < Due + 5 ? (1m, 1m, 1m, 1m) : (2m, 2m, 2m, 2m)).Run();

        AssertFill(result.Fills[2], "AAAUSDT-PERP", OrderSide.Buy, 2_000m, 2m, Due + 5);
    }

    [Fact]
    public void One_netted_hedge_follows_the_open_shorts()
    {
        BacktestResult result = new Market(40)
            .Add("AAAUSDT-PERP", Listed, 1m, h => h == Due + 50 ? (1m, 1.6m, 1m, 1m) : (1m, 1m, 1m, 1m))
            .Add("BBBUSDT-PERP", Listed + 24, 1m)
            .Run();

        Assert.Equal(
            [(Due, 0.040m), (Due + 24, 0.080m), (Due + 50, 0.040m), (Term + 24, 0m)],
            HedgeAfterEachHour(result));
    }

    [Fact]
    public void A_short_receives_a_positive_rate_and_its_long_hedge_pays_one()
    {
        // The settlement of the entry hour comes before the entry and is not ours. The last one, at the exit hour, is.
        BacktestResult result = new Market(40).Add("AAAUSDT-PERP", Listed, 1m)
            .Funding("AAAUSDT-PERP", Due, 0.01m)
            .Funding("AAAUSDT-PERP", Due + 8, 0.001m)
            .Funding(Market.Hedge, Due + 8, 0.0001m)
            .Funding("AAAUSDT-PERP", Term, -0.002m)
            .Funding("AAAUSDT-PERP", Term + 8, 0.01m)
            .Run();

        Assert.Equal(
            [(Due + 8, "AAAUSDT-PERP", 2m), (Due + 8, Market.Hedge, -0.2m), (Term, "AAAUSDT-PERP", -4m)],
            result.Funding.Select(f => (HourOf(f.Timestamp), f.MarketKey.Symbol.Value, f.Amount)));
        Assert.Equal((-4m * 2_000m * Market.Fee) + 2m - 0.2m - 4m, result.Currencies.Single().TotalPnl);
    }

    [Fact]
    public void A_contract_that_goes_silent_is_closed_a_day_later()
    {
        BacktestResult result = new Market(40).Add("AAAUSDT-PERP", Listed, 1m, h => h <= Due + 10 ? (1m, 1m, 1m, 1m) : null).Run();

        AssertFill(result.Fills[2], "AAAUSDT-PERP", OrderSide.Buy, 2_000m, 1m, Due + 10 + 24);
        Assert.Equal("no-data", result.Positions.Single(p => p.MarketKey == Market.Key("AAAUSDT-PERP")).ExitReason);
        Assert.Equal(4, result.Fills.Count);
    }

    [Fact]
    public void A_contract_that_was_trading_when_the_feed_began_is_not_a_listing() =>
        Assert.Empty(new Market(20).Add("OLDUSDT-PERP", 0, 1m).Run().Fills);

    [Fact]
    public void A_listing_with_no_candle_on_its_due_day_is_let_go()
    {
        BacktestResult result = new Market(40).Add("AAAUSDT-PERP", Listed, 1m, h => h < Due || h >= Due + 24 ? (1m, 1m, 1m, 1m) : null).Run();

        Assert.Empty(result.Fills);
    }

    [Fact]
    public void Only_as_many_names_as_there_are_slots_are_sold()
    {
        Market market = new(20) { Config = new ListingFadeConfig { HedgeMarketKey = Market.Key(Market.Hedge), MaxNames = 2 } };
        BacktestResult result = market.Add("AAAUSDT-PERP", Listed, 1m).Add("BBBUSDT-PERP", Listed, 1m).Add("CCCUSDT-PERP", Listed, 1m).Run();

        Assert.Equal(["AAAUSDT-PERP", "BBBUSDT-PERP"], Shorted(result));
    }

    [Fact]
    public void A_bad_month_stops_new_shorts_until_the_next_month()
    {
        // Four shorts marked 45% against us cost 3.6% of equity without touching a stop.
        Market market = new(45);
        foreach (string name in new[] { "AAA", "BBB", "CCC", "DDD" })
        {
            market.Add($"{name}USDT-PERP", Listed, 1m, h => h <= Due + 24 ? (1m, 1m, 1m, 1m) : (1.45m, 1.45m, 1.45m, 1.45m));
        }

        BacktestResult result = market.Add("JANUSDT-PERP", Listed + (10 * 24), 1m).Add("FEBUSDT-PERP", Listed + (28 * 24), 1m).Run();

        Assert.Equal(["AAAUSDT-PERP", "BBBUSDT-PERP", "CCCUSDT-PERP", "DDDUSDT-PERP", "FEBUSDT-PERP"], Shorted(result));
    }

    [Fact]
    public void A_thin_candle_fills_the_entry_in_parts_under_one_stop_for_the_whole_size()
    {
        // The engine lets an order take a tenth of a candle's volume: 1 000 of the 2 000 contracts each hour.
        BacktestResult result = new Market(40).Add("AAAUSDT-PERP", Listed, 1m, volume: 10_000m).Run();

        Assert.Equal([1_000m, 1_000m], result.Fills.Where(f => f.Side == OrderSide.Sell && f.MarketKey == Market.Key("AAAUSDT-PERP")).Select(f => f.LastQty.Value));
        Assert.Equal(2_000m, result.Orders.Single(o => o.Type == OrderType.StopMarket).Quantity.Value);
        Assert.Equal(0.040m, HedgeAfterEachHour(result)[1].Held);
        Assert.Equal(0m, HedgeAfterEachHour(result)[^1].Held);
        Assert.Equal(0, result.Trades.OpenPositions);
    }

    private static List<string> FillsUpTo(int hour, decimal later) => new Market(40)
        .Add("AAAUSDT-PERP", Listed, 1m, h => h <= hour ? (1m, 1.1m, 0.9m, 1m) : (later, later, later, later))
        .Add("BBBUSDT-PERP", Listed + 48, 1m, h => h <= hour ? (1m, 1.1m, 0.9m, 1m) : (later, later, later, later))
        .Run().Fills.Where(f => f.EventTime <= Market.Hour(hour))
        .Select(f => $"{HourOf(f.EventTime)} {f.MarketKey.Symbol} {f.Side} {f.LastQty} @ {f.LastPx}").ToList();

    private static IEnumerable<string> Shorted(BacktestResult result) =>
        result.Fills.Where(f => f.Side == OrderSide.Sell && f.MarketKey != Market.Key(Market.Hedge)).Select(f => f.MarketKey.Symbol.Value);

    private static List<(int Hour, decimal Held)> HedgeAfterEachHour(BacktestResult result)
    {
        decimal held = 0m;
        return result.Fills.Where(f => f.MarketKey == Market.Key(Market.Hedge)).GroupBy(f => HourOf(f.EventTime))
            .Select(g => (g.Key, held += g.Sum(f => f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value))).ToList();
    }

    private static int HourOf(UnixNanos time) => (int)((time.Value - Market.Start.Value) / UnixNanos.NanosPerHour);

    private static void AssertFill(FillReportRow fill, string symbol, OrderSide side, decimal quantity, decimal price, int hour) =>
        Assert.Equal((symbol, side, quantity, price, hour), (fill.MarketKey.Symbol.Value, fill.Side, fill.LastQty.Value, fill.LastPx.Value, HourOf(fill.EventTime)));
}
