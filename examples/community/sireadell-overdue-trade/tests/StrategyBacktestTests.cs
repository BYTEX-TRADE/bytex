using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Examples;

namespace Sireadell.OverdueTrade.Tests;

// End to end through the Engine's own backtest. Every run starts with the same five closes: 46000, 50000, 46000,
// 50000, 51000. At 51,000 the budget is 0.0128 x 51,000^2 = 33,292,800. From the end the squares are 1, 16, 16 and 16
// million, so the window is the four closes before the last. 51,000 is above them and 50,000 was not above the first
// 50,000: a signal at the close of candle 5 and at no close before it. Candle 6 opens at 51,000, and there the
// strategy buys 25,000 / 51,000 = 0.490196 BTC, with a stop at 46,920 and a target at 59,160.
public sealed class StrategyBacktestTests
{
    private const decimal Size = 0.490196m;

    private static List<Bar> Entry(decimal volumeOfEntry = 1_000m) =>
        [.. Candles.Path(1, 46_000m, 46_000m, 50_000m, 46_000m, 50_000m, 51_000m), Candles.Make(6, 51_000m, 51_000m, volumeOfEntry)];

    private static BacktestResult Run(IEnumerable<Bar> bars, Func<OverdueTradeConfig, OverdueTradeConfig>? change = null)
    {
        OverdueTradeConfig config = new()
        {
            StrategyId = new StrategyId("OverdueTrade-T"),
            MarketKey = Candles.Pair.Id,
            CandleSeries = Candles.Series,
        };

        using BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(Candles.Pair);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestData.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        engine.AddData(bars.Cast<IData>());
        engine.AddStrategy(new OverdueTradeStrategy(change is null ? config : change(config)));
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return result;
    }

    private static void AssertFill(FillReportRow fill, OrderSide side, int candle, decimal quantity, decimal price)
    {
        Assert.Equal(side, fill.Side);
        Assert.Equal(Candles.Time(candle).Value, fill.EventTime.Value);
        Assert.Equal(quantity, fill.LastQty.Value);
        Assert.Equal(price, fill.LastPx.Value);
    }

    /// <summary>No order of the run may still be waiting once the trade is over.</summary>
    private static void AssertNothingRests(BacktestResult result) =>
        Assert.All(result.Orders, o => Assert.True(
            o.Status is OrderStatus.Filled or OrderStatus.Canceled or OrderStatus.Expired, $"{o.Type} is {o.Status}"));

    [Fact]
    public void The_signal_buys_a_quarter_of_equity_at_the_next_open()
    {
        BacktestResult result = Run(Entry());

        AssertFill(Assert.Single(result.Fills), OrderSide.Buy, 6, Size, 51_000m);
    }

    [Fact]
    public void A_fall_to_the_stop_sells_at_the_stop()
    {
        BacktestResult result = Run([.. Entry(), .. Candles.Path(7, 51_000m, 46_500m, 46_500m)]);

        Assert.Equal(2, result.Fills.Count);
        AssertFill(result.Fills[1], OrderSide.Sell, 7, Size, 46_920m);
        AssertNothingRests(result);
    }

    [Fact]
    public void A_rise_to_the_target_sells_at_the_target()
    {
        // The rise uses 4 + 4 + 4 + 4 million on the way, well inside the budget.
        BacktestResult result = Run([.. Entry(), .. Candles.Path(7, 51_000m, 53_000m, 55_000m, 57_000m, 59_000m, 60_000m)]);

        Assert.Equal(2, result.Fills.Count);
        AssertFill(result.Fills[1], OrderSide.Sell, 11, Size, 59_160m);
        AssertNothingRests(result);
    }

    [Fact]
    public void A_trade_that_goes_nowhere_is_sold_when_its_movement_is_used_up()
    {
        // Four changes of 3,000 are 36 million at the close of candle 10. Three are 27 million, still inside the budget.
        List<Bar> bars = [.. Entry(), .. Candles.Path(7, 51_000m, 54_000m, 51_000m, 54_000m, 51_000m), Candles.Make(11, 51_200m, 51_200m), Candles.Make(12, 51_200m, 51_200m)];

        BacktestResult movement = Run(bars);
        BacktestResult none = Run(bars, c => c with { ExitClock = ExitClock.None });
        BacktestResult looser = Run(bars, c => c with { OverdueFactor = 1.5m });

        Assert.Equal(2, movement.Fills.Count);
        AssertFill(movement.Fills[1], OrderSide.Sell, 11, Size, 51_200m);
        AssertNothingRests(movement);
        Assert.Single(none.Fills);
        Assert.Single(looser.Fills);
    }

    [Fact]
    public void When_one_candle_hits_the_stop_and_uses_the_budget_the_stop_wins()
    {
        // 51,000 to 45,000 is 36 million, over the budget, but the trade is gone before that close is known.
        BacktestResult result = Run([.. Entry(), .. Candles.Path(7, 51_000m, 45_000m, 45_000m, 45_000m)]);

        Assert.Equal(2, result.Fills.Count);
        AssertFill(result.Fills[1], OrderSide.Sell, 7, Size, 46_920m);
        AssertNothingRests(result);
    }

    [Fact]
    public void The_plain_time_stop_counts_candles_and_the_movement_clock_does_not()
    {
        // Nothing moves after the entry. Candles 6, 7 and 8 close in the trade, so a stop of 3 candles sells at 9.
        List<Bar> bars = [.. Entry(), .. Candles.Path(7, 51_000m, 51_000m, 51_000m, 51_000m, 51_000m, 51_000m)];

        BacktestResult time = Run(bars, c => c with { ExitClock = ExitClock.Bars, MaxBars = 3 });
        BacktestResult movement = Run(bars);

        Assert.Equal(2, time.Fills.Count);
        AssertFill(time.Fills[1], OrderSide.Sell, 9, Size, 51_000m);
        AssertNothingRests(time);
        Assert.Single(movement.Fills);
    }

    [Fact]
    public void An_entry_filled_in_part_is_protected_for_the_part_that_filled()
    {
        // The venue gives an order at most a tenth of a candle's volume. Candle 6 trades 1 BTC, so 0.1 is bought and
        // the rest is dropped at that open.
        BacktestResult result = Run([.. Entry(volumeOfEntry: 1m), .. Candles.Path(7, 51_000m, 46_500m, 46_500m)]);

        Assert.Equal(2, result.Fills.Count);
        AssertFill(result.Fills[0], OrderSide.Buy, 6, 0.1m, 51_000m);
        AssertFill(result.Fills[1], OrderSide.Sell, 7, 0.1m, 46_920m);
        AssertNothingRests(result);
    }

    [Fact]
    public void An_overdue_sale_filled_in_part_goes_on_at_the_next_opens()
    {
        // From candle 11 each candle trades 1 BTC, so the sale takes four times 0.1 and then the last 0.090196.
        List<Bar> bars = [.. Entry(), .. Candles.Path(7, 51_000m, 54_000m, 51_000m, 54_000m, 51_000m)];
        bars.AddRange(Enumerable.Range(11, 7).Select(n => Candles.Make(n, 51_000m, 51_000m, 1m)));

        BacktestResult result = Run(bars);

        Assert.Equal(6, result.Fills.Count);
        for (int i = 0; i < 4; i++)
        {
            AssertFill(result.Fills[1 + i], OrderSide.Sell, 11 + i, 0.1m, 51_000m);
        }

        AssertFill(result.Fills[5], OrderSide.Sell, 15, 0.090196m, 51_000m);
        AssertNothingRests(result);
    }

    [Fact]
    public void Candles_after_a_fill_cannot_change_it()
    {
        List<Bar> rise = [.. Entry(), .. Candles.Path(7, 51_000m, 53_000m, 55_000m)];
        List<Bar> fall = [.. Entry(), .. Candles.Path(7, 51_000m, 46_500m, 46_500m)];

        FillReportRow first = Run(rise).Fills[0];
        FillReportRow second = Run(fall).Fills[0];

        Assert.Equal((first.EventTime.Value, first.LastQty.Value, first.LastPx.Value), (second.EventTime.Value, second.LastQty.Value, second.LastPx.Value));
    }

    [Fact]
    public void Two_runs_of_the_same_candles_fill_the_same_way()
    {
        List<Bar> bars = [.. Entry(), .. Candles.Path(7, 51_000m, 54_000m, 51_000m, 54_000m, 51_000m, 51_200m, 51_200m)];
        static string Print(BacktestResult r) => string.Join('|', r.Fills.Select(f => $"{f.EventTime.Value}:{f.Side}:{f.LastQty}:{f.LastPx}"));

        Assert.Equal(Print(Run(bars)), Print(Run(bars)));
    }

    [Fact]
    public void Settings_outside_their_range_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Run(Entry(), c => c with { StopFraction = 0m }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Run(Entry(), c => c with { MaxExposure = 1m }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Run(Entry(), c => c with { OverdueFactor = 0m }));
    }
}
