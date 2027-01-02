using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Sireadell.ShuffleTest.Tool;

namespace Sireadell.ShuffleTest.Tests;

// The judge decides whether this entry met its own marks, so its arithmetic is tested as well.
public sealed class ToolTests
{
    private const long Early = 1_600_000_000_000_000_000L;   // September 2020
    private const long Late = 1_700_000_000_000_000_000L;    // November 2023

    private static List<Trade> Trades(int early, decimal earlyUnits, int late, decimal lateUnits) =>
    [
        .. Enumerable.Repeat(new Trade(Early, Early, earlyUnits * 1_000m, 1_000m), early),
        .. Enumerable.Repeat(new Trade(Late, Late, lateUnits * 1_000m, 1_000m), late),
    ];

    private static List<IReadOnlyList<Trade>> Placebos(int weak, int strong) =>
        [.. Enumerable.Repeat(Trades(1, 0m, 1, 0m), weak), .. Enumerable.Repeat(Trades(1, 9m, 1, 9m), strong)];

    private static int[] Missed(IReadOnlyList<Trade> gate, IReadOnlyList<Trade> off, IReadOnlyList<IReadOnlyList<Trade>> placebos, decimal fall) =>
        [.. Judge.Marks(gate, off, placebos, fall).Where(m => !m.Passed).Select(m => m.Number)];

    [Fact]
    public void Every_mark_is_applied_exactly_at_its_edge()
    {
        List<Trade> off = Trades(5, 0.1m, 5, 0.1m);

        Assert.Empty(Missed(Trades(20, 0.2m, 20, 0.2m), off, Placebos(19, 1), 0.1499m));
        Assert.Equal(new[] { 2 }, Missed(Trades(20, 0.2m, 19, 0.2m), off, Placebos(19, 1), 0.1m));
        Assert.Equal(new[] { 4 }, Missed(Trades(20, 0.2m, 20, 0.2m), off, Placebos(18, 2), 0.1m));
        Assert.Equal(new[] { 6 }, Missed(Trades(20, 0.2m, 20, 0.2m), off, Placebos(20, 0), 0.15m));
    }

    [Fact]
    public void A_good_average_made_in_one_half_only_misses_the_fifth_mark()
    {
        // 0.3 and 0.05 average to 0.175, above the control's 0.1. The second half alone is below it.
        Assert.Equal(new[] { 5 }, Missed(Trades(20, 0.3m, 20, 0.05m), Trades(5, 0.1m, 5, 0.1m), Placebos(20, 0), 0.1m));
    }

    [Fact]
    public void Losing_less_than_the_controls_is_still_a_miss()
    {
        List<IReadOnlyList<Trade>> placebos = [.. Enumerable.Repeat(Trades(1, -1m, 1, -1m), 20)];

        Assert.Equal(new[] { 3, 5 }, Missed(Trades(20, -0.1m, 20, -0.1m), Trades(5, -0.5m, 5, -0.5m), placebos, 0.1m));
    }

    [Fact]
    public void A_replayed_trade_is_measured_against_the_risk_it_started_with()
    {
        // Window of four: 40,000 50,000 45,000 56,250 50,625, so the stop distance is a fall to 0.81 (see
        // StrategyBacktestTests) and 0.103963 coin is bought at the next candle, then sold at 60,000.
        CurrencyPair pair = Bytex.Examples.TestData.BtcUsdt();
        CandleSeries series = new(pair.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        decimal[] closes = [40_000m, 50_000m, 45_000m, 56_250m, 50_625m, 50_625m, 60_000m];
        List<Bar> bars = [.. closes.Select((c, i) => new Bar(series, pair.MakePrice(c), pair.MakePrice(c), pair.MakePrice(c), pair.MakePrice(c), pair.MakeQuantity(1m), new UnixNanos(i + 1), new UnixNanos(i + 1)))];
        Fill[] fills = [new(6, true, 0.103963m, 50_625m, 5m), new(7, false, 0.103963m, 60_000m, 6m)];

        Replay replay = Replay.From(bars, fills, new Dictionary<long, decimal>(), 100_000m, pair, new Settings { Window = 4 });

        Trade trade = Assert.Single(replay.Trades);
        Assert.Equal((0.103963m * 9_375m) - 11m, trade.Net);
        Assert.Equal(0.103963m * 50_625m * 0.19m, trade.Risk, 6);
        Assert.Equal(1, replay.SizesAsPlanned);
        Assert.Equal(0, replay.FillsOutsideCandle);
        Assert.False(replay.EndsHolding);
    }

    [Fact]
    public void Buy_and_hold_pays_one_fee_and_keeps_the_rest_in_cash()
    {
        // Half of 1,000 at 100 is 5 coins and a fee of 0.50. At 80 the account is 499.50 + 400, at 120 it is 1,099.50.
        CurrencyPair pair = Bytex.Examples.TestData.BtcUsdt();
        CandleSeries series = new(pair.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        Bar Make(int at, decimal open, decimal close) => new(series, pair.MakePrice(open), pair.MakePrice(Math.Max(open, close)),
            pair.MakePrice(Math.Min(open, close)), pair.MakePrice(close), pair.MakeQuantity(1m), new UnixNanos(at), new UnixNanos(at));

        (decimal gained, decimal fall) = Judge.BuyAndHold([Make(1, 100m, 80m), Make(2, 80m, 120m)], 0.5m, 1_000m, 0.001m);

        Assert.Equal(0.0995m, gained);
        Assert.Equal(0.1005m, fall);
    }

    [Fact]
    public void Calibration_counts_windows_that_share_no_move()
    {
        CurrencyPair pair = Bytex.Examples.TestData.BtcUsdt();
        CandleSeries series = new(pair.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));

        // 43 closes make one window of 42 moves, and each further window needs 42 more.
        Assert.Equal(1, Calibrate.Count(Bytex.Examples.TestData.RandomWalkBars(pair, series, 84), new Settings()).Windows);
        Assert.Equal(2, Calibrate.Count(Bytex.Examples.TestData.RandomWalkBars(pair, series, 85), new Settings()).Windows);
    }

    [Theory]
    [InlineData("1577836800000,7195.24000000,7196.25000000,7175.15000000,7177.02000000,511.81490100,1577851199999", 1_577_851_200_000_000_000L)]
    [InlineData("1735689600000000,93576.00000000,95000.00000000,93500.00000000,94000.00000000,511.81490100,1735703999999999", 1_735_704_000_000_000_000L)]
    public void Both_time_formats_are_stamped_at_the_end_of_their_four_hours(string line, long expected)
    {
        CurrencyPair pair = Binance.Pair("BTCUSDT");

        Bar bar = Binance.Parse(line, pair, Binance.Series(pair))!.Value;

        Assert.Equal(expected, bar.EventTime.Value);
        Assert.Equal(511.8149m, bar.Volume.Value);
        Assert.Null(Binance.Parse("open_time,open,high,low,close,volume", pair, Binance.Series(pair)));
    }
}
