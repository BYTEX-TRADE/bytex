using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Examples;

namespace Sireadell.BaselTrafficLight.Tests;

/// <summary>Daily candles written by hand on the Engine's sample BTC/USDT pair, and a run over them.</summary>
internal static class Candles
{
    public static readonly CurrencyPair Pair = TestData.BtcUsdt();

    public static readonly CandleSeries Series = new(Pair.Id, new SamplingRule(1, SamplingMethod.Day, PriceType.Last));

    /// <summary>
    /// Closes of 50,000 on odd days and 54,000 on even ones. Every losing day loses 4,000 / 54,000 = 7.407 %, so every
    /// forecast is 7.407 % too, and because a day must be worse than its forecast to count, none of them is an exception.
    /// </summary>
    public static IEnumerable<decimal> Swing(int days) => Enumerable.Range(1, days).Select(day => day % 2 == 1 ? 50_000m : 54_000m);

    /// <summary>502 swinging days, then ten falls each worse than the last (8.0 %, 8.5 % ... 12.5 %) with a full recovery after each, then three still days.</summary>
    public static IEnumerable<decimal> TenWorseningFalls() =>
        Swing(502)
            .Concat(Enumerable.Range(0, 10).SelectMany(i => new[] { 54_000m * (1m - (0.08m + (0.005m * i))), 54_000m }))
            .Concat(Enumerable.Repeat(54_000m, 3));

    public static UnixNanos Time(int day) =>
        UnixNanos.FromDateTimeOffset(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero)).AddNanos(day * UnixNanos.NanosPerDay);

    public static Bar Make(int day, decimal open, decimal close) => new(
        Series, Pair.MakePrice(open), Pair.MakePrice(Math.Max(open, close)), Pair.MakePrice(Math.Min(open, close)), Pair.MakePrice(close),
        Pair.MakeQuantity(1_000m), Time(day), Time(day));

    /// <summary>Days 1, 2, 3 ... each opening where the one before closed.</summary>
    public static List<Bar> Path(IEnumerable<decimal> closes)
    {
        List<Bar> bars = [];
        decimal? open = null;
        foreach (decimal close in closes)
        {
            bars.Add(Make(bars.Count + 1, open ?? close, close));
            open = close;
        }

        return bars;
    }

    public static BaselTrafficLightConfig Config() => new()
    {
        StrategyId = new StrategyId("BaselTrafficLight-T"),
        MarketKey = Pair.Id,
        CandleSeries = Series,
    };

    public static BacktestResult Run(IEnumerable<Bar> bars, BaselTrafficLightConfig? config = null)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig());
        engine.AddInstrument(Pair);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = TestData.Sim,
            AccountType = AccountType.Cash,
            StartingBalances = [new Money(100_000m, Currencies.USDT)],
        });
        engine.AddData(bars.Cast<IData>());
        engine.AddStrategy(new BaselTrafficLightStrategy(config ?? Config()));
        engine.Run();
        BacktestResult result = engine.GetResult();
        Assert.Empty(result.FaultedStrategies);
        return result;
    }
}
