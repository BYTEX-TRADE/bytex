using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Sireadell.ThereAndBack.Tool;

namespace Sireadell.ThereAndBack.Tests;

/// <summary>Runs over candles written by hand or made up, in the Engine and in the replay.</summary>
internal static class Run
{
    /// <summary>One coin's candles from its closes. Each day opens where the last one closed.</summary>
    public static DayCandle[] Closes(params decimal[] closes) =>
        [.. closes.Select((c, day) => Sample.Candle(day, day == 0 ? c : closes[day - 1], c))];

    public static Market Table(params DayCandle[][] coins) => Market.Of(
        [.. Sample.Coins.Take(coins.Length)],
        [.. coins.Select((candles, i) => (IReadOnlyList<Bar>)[.. candles.Select(c => Binance.ToBar(Sample.Pair(Sample.Coins[i]), c))])],
        [.. coins.Select((_, i) => Sample.Pair(Sample.Coins[i]).SizeIncrement.Value)]);

    public static IEnumerable<IData> Data(DayCandle[][] coins) =>
        coins.SelectMany((candles, i) => candles.Select(c => (IData)Binance.ToBar(Sample.Pair(Sample.Coins[i]), c)));

    public static (decimal[] Equity, BacktestResult Result) InEngine(DayCandle[][] coins, Plan? plan = null)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig());
        foreach (string code in Sample.Coins.Take(coins.Length))
        {
            engine.AddInstrument(Sample.Pair(code));
        }

        decimal[] equity = Baskets.InEngine(engine, Data(coins), Table(coins), plan ?? new Plan(), out BacktestResult result);
        Assert.Empty(result.FaultedStrategies);
        return (equity, result);
    }

    /// <summary>
    /// One entry per order. The Engine reports a sale in two parts when it is larger than the position it knows, as after a
    /// restart, where part of the coins came with the account.
    /// </summary>
    public static string Print(BacktestResult result) => string.Join('|', result.Fills
        .GroupBy(f => (f.EventTime.Value, f.MarketKey, f.Side, f.LastPx.Value))
        .Select(g => FormattableString.Invariant($"{g.Key.Item1}:{g.Key.MarketKey}:{g.Key.Side}:{g.Sum(f => f.LastQty.Value)}:{g.Key.Item4}")));
}
