using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Examples;

namespace Sireadell.OverdueTrade.Tests;

/// <summary>Candles written by hand, one minute each, on the Engine's sample BTC/USDT pair.</summary>
internal static class Candles
{
    public static readonly CurrencyPair Pair = TestData.BtcUsdt();

    public static readonly CandleSeries Series = new(Pair.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));

    public static UnixNanos Time(int number) =>
        UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero)).AddNanos(number * 60_000_000_000L);

    /// <summary>Candle <paramref name="number"/> from open to close, with no wicks.</summary>
    public static Bar Make(int number, decimal open, decimal close, decimal volume = 1_000m) => new(
        Series, Pair.MakePrice(open), Pair.MakePrice(Math.Max(open, close)), Pair.MakePrice(Math.Min(open, close)), Pair.MakePrice(close),
        Pair.MakeQuantity(volume), Time(number), Time(number));

    /// <summary>Candles that each open where the one before closed.</summary>
    public static List<Bar> Path(int first, decimal open, params decimal[] closes)
    {
        List<Bar> bars = [];
        foreach (decimal close in closes)
        {
            bars.Add(Make(first + bars.Count, open, close));
            open = close;
        }

        return bars;
    }
}
