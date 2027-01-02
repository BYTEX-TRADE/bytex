using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Examples;

namespace Sireadell.ShuffleTest.Tests;

// End to end through the Engine's own backtest, on candles written here so that every order can be worked out.
//
// The window is four moves instead of 42: up 25 %, down 10 %, up 25 %, down 10 %. The six possible orders of such moves
// split evenly: when the two falls touch, the price drops to 0.9 x 0.9 = 0.81 of its high, otherwise to 0.90. So the
// real order scores p of about one half, the stop distance is a fall to 0.81, and a pass level of 0.60 buys it.
public sealed class StrategyBacktestTests
{
    private static readonly CurrencyPair Pair = TestData.BtcUsdt();
    private static readonly CandleSeries Series = new(Pair.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));

    // 40,000 x 1.25 x 0.9 x 1.25 x 0.9 = 50,625, with the falls apart and with the falls touching.
    private static readonly decimal[] Apart = [40_000m, 50_000m, 45_000m, 56_250m, 50_625m];
    private static readonly decimal[] Touching = [40_000m, 50_000m, 45_000m, 40_500m, 50_625m];

    private static UnixNanos At(int minute) =>
        UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero)).AddNanos(minute * 60_000_000_000L);

    private static Bar Candle(int minute, decimal open, decimal high, decimal low, decimal close, decimal volume = 1_000m) =>
        new(Series, Pair.MakePrice(open), Pair.MakePrice(high), Pair.MakePrice(low), Pair.MakePrice(close), Pair.MakeQuantity(volume), At(minute), At(minute));

    private static Bar Flat(int minute, decimal price, decimal volume = 1_000m) => Candle(minute, price, price, price, price, volume);

    private static IEnumerable<Bar> Flats(int from, int count, decimal price) => Enumerable.Range(from, count).Select(m => Flat(m, price));

    /// <summary>Minutes 1 to 5. The window is full, and tested, at the close of minute 5.</summary>
    private static IEnumerable<Bar> Signal(decimal[] closes) => closes.Select((close, i) => Flat(i + 1, close));

    private static ShuffleTestConfig Small() => new()
    {
        StrategyId = new StrategyId("ShuffleTest-T"),
        MarketKey = Pair.Id,
        CandleSeries = Series,
        Window = 4,
        PassLevel = 0.60m,
        MaxBarsHeld = 100,
    };

    private static BacktestEngine Engine(IEnumerable<Bar> bars, ShuffleTestStrategy strategy)
    {
        BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(Pair);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestData.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        engine.AddData(bars.Cast<IData>());
        engine.AddStrategy(strategy);
        return engine;
    }

    private static BacktestResult Run(IEnumerable<Bar> bars, ShuffleTestConfig config)
    {
        using BacktestEngine engine = Engine(bars, new ShuffleTestStrategy(config));
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return result;
    }

    private static string Print(BacktestResult result) =>
        string.Join('|', result.Fills.Select(f => $"{f.EventTime.Value}:{f.Side}:{f.LastQty}:{f.LastPx}"));

    [Fact]
    public void A_smooth_order_is_bought_at_the_next_open_with_one_percent_at_risk()
    {
        BacktestResult result = Run([.. Signal(Apart), .. Flats(6, 3, 50_625m)], Small());

        FillReportRow buy = Assert.Single(result.Fills);
        Assert.Equal(OrderSide.Buy, buy.Side);
        Assert.Equal(At(6), buy.EventTime);

        // 1,000 at risk / (50,625 x 0.19) = 0.1039636..., rounded down to the lot of 0.000001.
        Assert.Equal(0.103963m, buy.LastQty.Value);
        Assert.Equal(50_625m, buy.LastPx.Value);

        // The stop goes to the venue with the fill, at 50,625 x 0.81.
        OrderReportRow stop = Assert.Single(result.Orders, o => o.Type == OrderType.StopMarket);
        Assert.Equal(OrderSide.Sell, stop.Side);
        Assert.Equal(0.103963m, stop.Quantity.Value);
        Assert.Equal(41_006.25m, stop.TriggerPrice!.Value.Value);
    }

    [Fact]
    public void The_same_moves_with_the_falls_together_are_refused_by_the_gate_and_bought_by_the_control()
    {
        List<Bar> bars = [.. Signal(Touching), .. Flats(6, 3, 50_625m)];

        Assert.Empty(Run(bars, Small()).Orders);

        FillReportRow buy = Assert.Single(Run(bars, Small() with { Mode = EntryMode.Off }).Fills);
        Assert.Equal(0.103963m, buy.LastQty.Value);      // same size and same stop distance as the gate would use
    }

    [Fact]
    public void The_placebo_buys_about_half_of_the_time_whatever_the_real_order_was()
    {
        // Half of all random orders keep the falls apart and score near one half, under 0.60. The rest score 1.
        List<Bar> bars = [.. Signal(Touching), Flat(6, 50_625m)];
        int bought = Enumerable.Range(1, 60).Count(seed => Run(bars, Small() with { Mode = EntryMode.Placebo, Seed = seed }).Fills.Count > 0);

        Assert.InRange(bought, 15, 45);                  // 30 expected, standard error 3.9
    }

    [Fact]
    public void A_window_that_fell_is_never_bought_even_by_the_control()
    {
        // The falls are apart, but the window ends 2 % under its start.
        BacktestResult result = Run(Signal([50_000m, 45_000m, 50_000m, 45_000m, 49_000m]), Small() with { Mode = EntryMode.Off });

        Assert.Empty(result.Orders);
    }

    [Fact]
    public void The_stop_rises_with_the_highest_close_stays_there_and_sells()
    {
        List<Bar> bars =
        [
            .. Signal(Apart),
            Flat(6, 50_625m),
            Candle(7, 50_625m, 60_000m, 50_625m, 60_000m),   // new highest close: stop to 48,600
            Candle(8, 60_000m, 60_000m, 55_000m, 55_000m),   // a lower close: the stop stays
            Candle(9, 55_000m, 55_000m, 47_000m, 47_000m),   // through the stop
            .. Flats(10, 4, 47_000m),
        ];

        BacktestResult result = Run(bars, Small());

        Assert.Equal(2, result.Fills.Count);
        FillReportRow sale = result.Fills[1];
        Assert.Equal(OrderSide.Sell, sale.Side);
        Assert.Equal(At(9), sale.EventTime);
        Assert.Equal(0.103963m, sale.LastQty.Value);
        Assert.Equal(48_600m, sale.LastPx.Value);

        // 0.103963 x (48,600 - 50,625) = -210.525075. Fees 0.1 % of 5,263.126875 and of 5,052.6018. The Engine rounds
        // money to the currency's own precision, so this is compared to the cent.
        decimal expected = 100_000m - 210.525075m - 5.263126875m - 5.0526018m;
        Assert.Equal(expected, result.EquityCurves[Currencies.USDT][^1].Equity, 2);
        Assert.Equal(1, result.Trades.ClosedPositions);
    }

    [Fact]
    public void A_position_is_sold_at_the_open_after_its_last_allowed_bar()
    {
        // Filled at the open of minute 6. Closes 6, 7 and 8 are the three bars, so the sale is at the open of minute 9.
        BacktestResult result = Run([.. Signal(Apart), .. Flats(6, 6, 50_625m)], Small() with { MaxBarsHeld = 3 });

        Assert.Equal(2, result.Fills.Count);
        Assert.Equal(OrderSide.Sell, result.Fills[1].Side);
        Assert.Equal(At(9), result.Fills[1].EventTime);
        Assert.Equal(OrderStatus.Canceled, Assert.Single(result.Orders, o => o.Type == OrderType.StopMarket).Status);
        Assert.Equal("time", Assert.Single(result.Positions).ExitReason);
    }

    [Fact]
    public void A_time_exit_into_thin_bars_is_repeated_until_nothing_is_left()
    {
        // An order may take a tenth of a bar's volume: 0.05 of 0.5. 0.103963 needs three bars.
        List<Bar> bars = [.. Signal(Apart), .. Flats(6, 3, 50_625m), Flat(9, 50_625m, 0.5m), Flat(10, 50_625m, 0.5m), .. Flats(11, 4, 50_625m)];

        BacktestResult result = Run(bars, Small() with { MaxBarsHeld = 3 });

        Assert.Equal(0.103963m, result.Fills.Where(f => f.Side == OrderSide.Sell).Sum(f => f.LastQty.Value));
        Assert.Equal(1, result.Trades.ClosedPositions);
        Assert.True(result.Fills.Count(f => f.Side == OrderSide.Sell) >= 3);
    }

    [Fact]
    public void An_open_below_the_stop_is_sold_at_once()
    {
        // The buy fills at 40,000, already under the stop at 41,006.25. No stop can protect that, so it is sold.
        BacktestResult result = Run([.. Signal(Apart), .. Flats(6, 6, 40_000m)], Small());

        Assert.Equal(2, result.Fills.Count);
        Assert.Equal(OrderSide.Buy, result.Fills[0].Side);
        Assert.Equal(OrderSide.Sell, result.Fills[1].Side);
        Assert.Equal(40_000m, result.Fills[1].LastPx.Value);
        Assert.Equal(1, result.Trades.ClosedPositions);
    }

    [Fact]
    public void Two_runs_of_the_same_candles_fill_the_same_way()
    {
        IReadOnlyList<Bar> bars = TestData.RandomWalkBars(Pair, Series, 1_500);
        ShuffleTestConfig config = Small() with { Window = 42, Mode = EntryMode.Off, MaxBarsHeld = 42 };

        // The thin generated candles fill orders in parts, and the sizes come out of the shuffles.
        string first = Print(Run(bars, config));

        Assert.NotEmpty(first);
        Assert.Equal(first, Print(Run(bars, config)));
    }

    [Fact]
    public void A_restart_before_the_signal_buys_what_the_unbroken_run_buys()
    {
        List<Bar> bars = [.. Signal(Apart), .. Flats(6, 3, 50_625m)];
        ShuffleTestStrategy before = new(Small());
        using BacktestEngine first = Engine(bars.Take(3), before);
        first.Run();
        IDictionary<string, byte[]> state = before.Save();

        ShuffleTestStrategy after = new(Small());
        using BacktestEngine second = Engine(bars.Skip(3), after);
        second.Cache.SaveRuntimeModuleState(after.RuntimeModuleId, state);
        after.Load();
        second.Run();

        string unbroken = Print(Run(bars, Small()));
        Assert.NotEmpty(unbroken);
        Assert.Equal(unbroken, Print(second.GetResult()));
    }

    [Fact]
    public void Settings_that_make_no_sense_are_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShuffleTestStrategy(Small() with { Window = 1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShuffleTestStrategy(Small() with { PassLevel = 1m }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ShuffleTestStrategy(Small() with { MaxExposure = 1m }));
    }
}
