using System.Globalization;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Examples;

namespace Sireadell.FastKnock.Tests;

/// <summary>
/// Written candles of 15 minutes. Four quiet weeks come first: every hour closes at 50,000 or 50,250 in turn. The ladder
/// is laid at the close of Monday 6 January 2025 00:00 UTC, at 50,000.
/// </summary>
internal static class Market
{
    public const long Quarter = 900_000_000_000L;

    public static readonly CurrencyPair Pair = TestData.BtcUsdt();

    public static readonly CandleSeries Series = new(Pair.Id, new SamplingRule(15, SamplingMethod.Minute, PriceType.Last));

    public static readonly long Monday = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 6, 0, 0, 0, TimeSpan.Zero)).Value;

    public static FastKnockConfig Config => new() { StrategyId = new StrategyId("FastKnock-T"), CandleSeries = [Series] };

    /// <summary>The weekly move the four quiet weeks measure.</summary>
    public static readonly decimal Sigma = Quiet();

    public static decimal Step(decimal moves) => KnockRule.Down(50_000m * (1m - (moves * Sigma)), 0.01m);

    /// <summary>The quiet weeks, then one candle per close, opening where the last one closed, starting at 00:15.</summary>
    public static List<Bar> Bars(params IEnumerable<decimal> closes)
    {
        List<Bar> bars = [];
        decimal open = 50_000m;
        for (long at = Monday - (672 * 4 * Quarter); at <= Monday; at += Quarter)
        {
            long hour = (at + (4 * Quarter) - 1) / (4 * Quarter);
            decimal close = (hour - (Monday / (4 * Quarter))) % 2 == 0 ? 50_000m : 50_250m;
            bars.Add(Candle(at, open, close));
            open = close;
        }

        long next = Monday + Quarter;
        foreach (decimal close in closes)
        {
            bars.Add(Candle(next, open, close));
            open = close;
            next += Quarter;
        }

        return bars;
    }

    public static Bar Candle(long at, decimal open, decimal close, decimal volume = 1_000m) => new(
        Series, Pair.MakePrice(open), Pair.MakePrice(Math.Max(open, close)), Pair.MakePrice(Math.Min(open, close)), Pair.MakePrice(close),
        Pair.MakeQuantity(volume), new UnixNanos(at), new UnixNanos(at));

    public static IEnumerable<decimal> Flat(decimal price, int candles) => Enumerable.Repeat(price, candles);

    /// <summary>The stamp of the candle that closes this many quarters of an hour after the ladder was laid.</summary>
    public static long At(int quarters) => Monday + (quarters * Quarter);

    public static BacktestEngine Engine(IEnumerable<Bar> bars, FastKnockStrategy strategy, params Money[] balances) => Engine(bars, strategy, TimeSpan.Zero, balances);

    public static BacktestEngine Engine(IEnumerable<Bar> bars, FastKnockStrategy strategy, TimeSpan latency, params Money[] balances)
    {
        BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(Pair);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestData.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = balances.Length > 0 ? balances : [new Money(100_000m, Currencies.USDT)],
            FillModel = new FillModel(0m),
            LatencyModel = LatencyModel.Uniform(latency),
        });
        engine.AddData(bars.Cast<IData>());
        engine.AddStrategy(strategy);
        return engine;
    }

    public static BacktestResult Run(IEnumerable<Bar> bars, Func<FastKnockConfig, FastKnockConfig>? change = null, TimeSpan latency = default)
    {
        using BacktestEngine engine = Engine(bars, new FastKnockStrategy(change is null ? Config : change(Config)), latency);
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        Assert.Empty(result.Orders.Where(o => o.Status is OrderStatus.Rejected or OrderStatus.Denied).Select(o => $"{o.Side} {o.Type} {o.Quantity} at {o.Price}{o.TriggerPrice} {o.Status} {(o.TsLast.Value - Monday) / Quarter}"));
        return result;
    }

    public static string Print(FillReportRow f) => string.Create(CultureInfo.InvariantCulture, $"{f.EventTime.Value}:{f.Side}:{f.LastQty}:{f.LastPx}");

    private static decimal Quiet()
    {
        List<(long, decimal)> hours = [.. Enumerable.Range(0, 673).Select(i => (Monday - ((672L - i) * KnockRule.HourNanos), i % 2 == 0 ? 50_000m : 50_250m))];
        return KnockRule.WeeklyMove(hours, Monday, 672, 640)!.Value;
    }
}
