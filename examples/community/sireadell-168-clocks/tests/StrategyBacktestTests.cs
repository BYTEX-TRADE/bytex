using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Examples;

namespace Sireadell.Clocks168.Tests;

// End to end through the Engine's own backtest, on candles written here so the expected outcome can be worked out.
// Candle i is stamped i hours after Monday 6 January 2025 00:00 UTC, so it belongs to clock i mod 168. The average is one
// week long here: a clock says yes when its close is above its close of the week before.
public sealed class StrategyBacktestTests
{
    private const int Week = ClockRule.Clocks;

    private static readonly CurrencyPair Pair = TestData.BtcUsdt();
    private static readonly CandleSeries Series = new(Pair.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    private static UnixNanos At(int hour) =>
        UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 6, 0, 0, 0, TimeSpan.Zero)).AddNanos(hour * 3_600_000_000_000L);

    private static Bar Candle(int hour, decimal open, decimal high, decimal low, decimal close) => new(
        Series, Pair.MakePrice(open), Pair.MakePrice(high), Pair.MakePrice(low), Pair.MakePrice(close), Pair.MakeQuantity(1_000m), At(hour), At(hour));

    private static IEnumerable<Bar> Flat(int from, int to, decimal price) =>
        Enumerable.Range(from, to - from + 1).Select(i => Candle(i, price, price, price, price));

    /// <summary>One week at 50,000, then 51,000 up to and including hour <paramref name="to"/>: from hour 168 one more clock says yes each hour.</summary>
    private static List<Bar> StepUp(int to) => [.. Flat(0, Week - 1, 50_000m), .. Flat(Week, to, 51_000m)];

    private static ClocksStrategy Make(Func<ClocksConfig, ClocksConfig>? change = null)
    {
        ClocksConfig config = new()
        {
            StrategyId = new StrategyId("Clocks-T"),
            MarketKey = Pair.Id,
            CandleSeries = Series,
            Weeks = 1,
        };
        return new ClocksStrategy(change is null ? config : change(config));
    }

    private static BacktestEngine Engine(IEnumerable<Bar> bars, ClocksStrategy strategy, params Money[] balances)
    {
        BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(Pair);
        engine.AddVenue(new SimulatedVenueConfig { Venue = TestData.Sim, AccountType = AccountType.Cash, StartingBalances = [.. balances] });
        engine.AddData(bars.Cast<IData>());
        engine.AddStrategy(strategy);
        return engine;
    }

    private static BacktestResult Run(IEnumerable<Bar> bars, Func<ClocksConfig, ClocksConfig>? change = null)
    {
        using BacktestEngine engine = Engine(bars, Make(change), new Money(100_000m, Currencies.USDT));
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return result;
    }

    private static string Print(FillReportRow f) => $"{f.EventTime.Value}:{f.Side}:{f.LastQty}:{f.LastPx}";

    private static decimal Coin(IEnumerable<FillReportRow> fills) => fills.Sum(f => f.Side == OrderSide.Buy ? f.LastQty.Value : -f.LastQty.Value);

    [Fact]
    public void The_ensemble_buys_in_steps_as_its_clocks_come_round()
    {
        BacktestResult result = Run(StepUp(2 * Week));

        // A step is four clocks: 4/168 of 95 % is 2.26 % of equity, over the 2 % band, and three would be 1.70 %.
        // The fourth yes is hour 171, so the first fill is the open of hour 172, and 168 / 4 = 42 steps fill the holding.
        Assert.Equal(42, result.Fills.Count);
        Assert.All(result.Fills, f => Assert.Equal(OrderSide.Buy, f.Side));
        FillReportRow first = result.Fills[0];
        Assert.Equal(At(172).Value, first.EventTime.Value);
        Assert.Equal(51_000m, first.LastPx.Value);
        Assert.Equal(0.044351m, first.LastQty.Value);   // 4/168 x 95,000 / 51,000 = 0.0443510..., rounded down to the lot
        Assert.Equal(At(336).Value, result.Fills[^1].EventTime.Value);
    }

    [Fact]
    public void A_single_clock_runs_the_whole_account_and_trades_only_after_its_own_hour()
    {
        // Clock 5 says yes at hour 173 and, with the price unchanged a week later, no at hour 341. Each is filled at the
        // next open, and hour 174 opens at 51,500 to show that the open is what is paid.
        List<Bar> bars = StepUp(344);
        bars[174] = Candle(174, 51_500m, 51_500m, 51_000m, 51_000m);

        BacktestResult result = Run(bars, c => c with { Mode = ClockMode.Single, Clock = 5 });

        Assert.Collection(
            result.Fills,
            buy =>
            {
                Assert.Equal(OrderSide.Buy, buy.Side);
                Assert.Equal(At(174).Value, buy.EventTime.Value);
                Assert.Equal(1.862745m, buy.LastQty.Value);   // 95,000 / 51,000 = 1.8627450..., rounded down
                Assert.Equal(51_500m, buy.LastPx.Value);
            },
            sell =>
            {
                Assert.Equal(OrderSide.Sell, sell.Side);
                Assert.Equal(At(342).Value, sell.EventTime.Value);
                Assert.Equal(1.862745m, sell.LastQty.Value);
            });
    }

    [Fact]
    public void The_even_team_gives_each_of_its_84_clocks_twice_the_say()
    {
        BacktestResult result = Run(StepUp(172), c => c with { Mode = ClockMode.Team, Teams = 2, Clock = 0 });

        // Clocks 0 and 2 have said yes by hour 170: 2/84 is the same 4/168, bought at the open of hour 171.
        FillReportRow buy = Assert.Single(result.Fills);
        Assert.Equal(At(171).Value, buy.EventTime.Value);
        Assert.Equal(0.044351m, buy.LastQty.Value);
    }

    [Fact]
    public void The_hold_control_buys_once_and_has_no_stop()
    {
        List<Bar> bars = [.. Flat(0, 5, 50_000m), Candle(6, 50_000m, 50_000m, 30_000m, 30_000m), .. Flat(7, 9, 30_000m)];

        BacktestResult result = Run(bars, c => c with { Mode = ClockMode.Hold });

        // 95,000 / 50,000 at the second candle. After the 40 % fall the coin is 57,000 of 61,905, or 92 % of equity: the gap
        // to 95 % is then over the band, so the control tops up once. It never sells.
        Assert.Equal(1.9m, result.Fills[0].LastQty.Value);
        Assert.Equal(At(1).Value, result.Fills[0].EventTime.Value);
        Assert.Equal(2, result.Fills.Count);
        Assert.All(result.Fills, f => Assert.Equal(OrderSide.Buy, f.Side));
    }

    [Fact]
    public void A_stop_hit_sells_everything_and_the_way_back_is_one_clock_an_hour()
    {
        // 133 clocks say yes by hour 300. Hour 301 falls through the stop at 0.8 x 51,000 = 40,800, then the price recovers.
        List<Bar> bars = [.. StepUp(300), Candle(301, 51_000m, 51_000m, 39_000m, 40_000m), .. Flat(302, 314, 52_000m)];

        BacktestResult result = Run(bars);

        FillReportRow stop = Assert.Single(result.Fills, f => f.Side == OrderSide.Sell);
        Assert.Equal(At(301).Value, stop.EventTime.Value);
        Assert.InRange(stop.LastPx.Value, 40_700m, 40_800m);
        Assert.Equal(0m, Coin(result.Fills.Where(f => f.EventTime.Value <= At(301).Value)));

        // The first new yes is hour 302, so the fourth is 305, the eighth 309 and the twelfth 313, each filled an hour later.
        // Had the old votes been kept, some 137 clocks would have bought at once.
        long[] back = [.. result.Fills.Where(f => f.EventTime.Value > At(301).Value).Select(f => f.EventTime.Value)];
        long[] expected = [At(306).Value, At(310).Value, At(314).Value];
        Assert.Equal(expected, back);
    }

    [Fact]
    public void Coin_that_stays_after_a_part_sale_keeps_its_stop()
    {
        // In the third week the clocks turn to no one by one: at hour 339 four have, and a step is sold at the open of 340.
        // Candle 340 then falls through 40,800. The rest must go at the stop, not at 30,000 an hour later.
        List<Bar> bars = [.. StepUp(339), Candle(340, 51_000m, 51_000m, 30_000m, 30_000m), .. Flat(341, 343, 30_000m)];

        BacktestResult result = Run(bars);

        FillReportRow[] sold = [.. result.Fills.Where(f => f.Side == OrderSide.Sell)];
        Assert.Equal(2, sold.Length);
        Assert.All(sold, f => Assert.Equal(At(340).Value, f.EventTime.Value));
        Assert.Equal(51_000m, sold[0].LastPx.Value);
        Assert.InRange(sold[1].LastPx.Value, 40_700m, 40_800m);
        Assert.Equal(0m, Coin(result.Fills));
    }

    [Fact]
    public void What_happens_later_cannot_change_an_earlier_fill()
    {
        static decimal Price(int i) => 50_000m + (20 * (i * 37 % 101));
        static Bar Step(int i, decimal from, decimal to) => Candle(i, from, Math.Max(from, to), Math.Min(from, to), to);
        List<Bar> bars = [.. Enumerable.Range(1, 500).Select(i => Step(i, Price(i - 1), Price(i)))];
        List<Bar> other = [.. bars.Take(400), .. Enumerable.Range(401, 100).Select(i => Candle(i, 30_000m, 30_000m, 30_000m, 30_000m))];

        string[] one = [.. Run(bars).Fills.Where(f => f.EventTime.Value <= At(400).Value).Select(Print)];
        string[] two = [.. Run(other).Fills.Where(f => f.EventTime.Value <= At(400).Value).Select(Print)];

        Assert.NotEmpty(one);
        Assert.Equal(one, two);
    }

    [Fact]
    public void Saved_and_restarted_it_trades_as_the_unbroken_run()
    {
        // Hour 217 is the fiftieth yes, between two steps, so no order is on its way when the first run ends.
        const int split = 217;
        List<Bar> bars = StepUp(2 * Week);
        string[] unbroken = [.. Run(bars).Fills.Select(Print)];

        ClocksStrategy before = Make();
        using BacktestEngine first = Engine(bars.Take(split + 1), before, new Money(100_000m, Currencies.USDT));
        first.Run();
        IReadOnlyList<FillReportRow> early = first.GetResult().Fills;
        IDictionary<string, byte[]> state = before.Save();

        decimal cash = 100_000m - early.Sum(f => (f.LastQty.Value * f.LastPx.Value) + f.Commission.Amount);
        ClocksStrategy after = Make();
        using BacktestEngine second = Engine(bars.Skip(split + 1), after, new Money(cash, Currencies.USDT), new Money(Coin(early), Currencies.BTC));
        second.Cache.SaveRuntimeModuleState(after.RuntimeModuleId, state);
        after.Load();
        Assert.Equal(50, after.Votes);
        second.Run();

        string[] joined = [.. early.Select(Print), .. second.GetResult().Fills.Select(Print)];
        Assert.Equal(unbroken, joined);
    }

    [Fact]
    public void Two_runs_of_the_same_candles_fill_the_same_way()
    {
        IReadOnlyList<Bar> bars = TestData.RandomWalkBars(Pair, Series, 1_000);

        string[] one = [.. Run(bars).Fills.Select(Print)];
        string[] two = [.. Run(bars).Fills.Select(Print)];

        Assert.NotEmpty(one);
        Assert.Equal(one, two);
    }
}
