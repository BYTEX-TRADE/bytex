using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Examples;

namespace Sireadell.DrawdownFloor.Tests;

// End to end through the Engine's own backtest, on candles written here so the expected outcome can be worked out.
public sealed class StrategyBacktestTests
{
    private static readonly CurrencyPair Pair = TestData.BtcUsdt();
    private static readonly CandleSeries Series = new(Pair.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));

    private static Bar Candle(int minute, decimal open, decimal high, decimal low, decimal close)
    {
        UnixNanos at = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero)).AddNanos(minute * 60_000_000_000L);
        return new Bar(Series, Pair.MakePrice(open), Pair.MakePrice(high), Pair.MakePrice(low), Pair.MakePrice(close), Pair.MakeQuantity(1_000m), at, at);
    }

    private static List<Bar> Flat(int from, int count, decimal price) =>
        [.. Enumerable.Range(from, count).Select(i => Candle(i, price, price, price, price))];

    private static BacktestResult Run(IEnumerable<Bar> bars, Func<DrawdownFloorConfig, DrawdownFloorConfig>? change = null)
    {
        DrawdownFloorConfig config = new()
        {
            StrategyId = new StrategyId("DrawdownFloor-T"),
            MarketKey = Pair.Id,
            CandleSeries = Series,
        };

        using BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(Pair);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestData.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        engine.AddData(bars.Cast<IData>());
        engine.AddStrategy(new DrawdownFloorStrategy(change is null ? config : change(config)));
        engine.Run();
        return engine.GetResult();
    }

    private static decimal Final(BacktestResult result) => result.EquityCurves[Currencies.USDT][^1].Equity;

    /// <summary>The lowest close equity as a share of the best close equity before it.</summary>
    private static decimal WorstToPeak(BacktestResult result)
    {
        decimal peak = 0m;
        decimal worst = 1m;
        foreach (EquityPoint point in result.EquityCurves[Currencies.USDT])
        {
            if (peak > 0m)
            {
                worst = Math.Min(worst, point.Equity / peak);
            }

            peak = Math.Max(peak, point.Equity);
        }

        return worst;
    }

    private static List<Bar> Falling(int count, decimal step)
    {
        List<Bar> bars = [];
        decimal price = 50_000m;
        for (int i = 1; i <= count; i++)
        {
            decimal next = price * (1m - step);
            bars.Add(Candle(i, price, price, next, next));
            price = next;
        }

        return bars;
    }

    [Fact]
    public void The_first_bar_buys_four_times_the_ten_percent_cushion()
    {
        BacktestResult result = Run(Flat(1, 5, 50_000m));

        FillReportRow buy = Assert.Single(result.Fills);
        Assert.Equal(OrderSide.Buy, buy.Side);
        Assert.Equal(0.8m, buy.LastQty.Value);           // 40,000 USDT at 50,000
        Assert.Equal(50_000m, buy.LastPx.Value);         // at the next candle's open
        Assert.Equal(40m, buy.Commission.Amount);        // 0.1 % taker
    }

    [Fact]
    public void In_a_long_fall_equity_never_closes_more_than_ten_percent_below_its_best()
    {
        // 0.2 % lower every minute for 600 minutes: the price ends 70 % down.
        BacktestResult floor = Run(Falling(600, 0.002m));
        BacktestResult mix = Run(Falling(600, 0.002m), c => c with { Rule = HoldingRule.ConstantMix });

        Assert.True(WorstToPeak(floor) >= 0.899m, $"worst equity/peak {WorstToPeak(floor)}");
        Assert.True(Final(floor) > 89_900m, $"final {Final(floor)}");
        Assert.True(Final(mix) < 75_000m, $"the 40 % mix should have lost far more, ended {Final(mix)}");
    }

    [Fact]
    public void A_crash_inside_one_candle_is_met_by_the_resting_stop_at_the_floor_price()
    {
        // Ten quiet minutes, then one candle from 50,000 to 30,000 (-40 %), then quiet again.
        List<Bar> bars = [.. Flat(1, 10, 50_000m), Candle(11, 50_000m, 50_000m, 30_000m, 30_000m), .. Flat(12, 5, 30_000m)];

        BacktestResult guarded = Run(bars);
        BacktestResult bare = Run(bars, c => c with { FloorStop = false });

        // With the stop: 0.8 coin sold near 37,505, where equity meets the floor of 0.9 x 99,960 (the equity after the
        // first fee). Without it: 0.8 coin is worth 16,000 less at 30,000, and the account ends near 83,960.
        Assert.InRange(Final(guarded), 89_800m, 90_000m);
        Assert.InRange(Final(bare), 83_000m, 84_500m);
        FillReportRow stop = Assert.Single(guarded.Fills, f => f.Side == OrderSide.Sell);
        Assert.InRange(stop.LastPx.Value, 37_400m, 37_600m);
    }

    [Fact]
    public void Inside_the_band_it_does_not_trade()
    {
        // Prices that move the target by less than 2 % of equity: one buy, nothing after it.
        List<Bar> bars = [.. Flat(1, 3, 50_000m), .. Flat(4, 3, 50_400m), .. Flat(7, 3, 49_700m)];

        BacktestResult result = Run(bars);

        Assert.Single(result.Fills);
    }

    [Fact]
    public void The_buy_and_hold_control_never_sells()
    {
        BacktestResult result = Run(Falling(300, 0.002m), c => c with { Rule = HoldingRule.BuyAndHold });

        Assert.All(result.Fills, f => Assert.Equal(OrderSide.Buy, f.Side));
        Assert.NotEmpty(result.Fills);
    }

    [Fact]
    public void Two_runs_of_the_same_candles_fill_the_same_way()
    {
        List<Bar> bars = Falling(400, 0.001m);
        static string Print(BacktestResult r) => string.Join('|', r.Fills.Select(f => $"{f.EventTime.Value}:{f.Side}:{f.LastQty}:{f.LastPx}"));

        Assert.Equal(Print(Run(bars)), Print(Run(bars)));
    }
}
