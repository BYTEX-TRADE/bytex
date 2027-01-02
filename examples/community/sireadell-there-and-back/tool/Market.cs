using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Data;

namespace Sireadell.ThereAndBack.Tool;

/// <summary>A table of days and coins read from a catalog, up to an end if there is one. A price of 0 means no candle.</summary>
public sealed record Market(string[] Coins, long[] Days, decimal[][] Open, decimal[][] Close, decimal[][] Volume, decimal[] Lot)
{
    public static Market Read(string catalog, IReadOnlyList<string> coins, long end = long.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(coins);
        MarketArchive archive = new(catalog);
        IReadOnlyList<Bar>[] bars = [.. coins.Select(c => archive.BarsAsync(Binance.Series(c)).GetAwaiter().GetResult().Where(b => b.EventTime.Value <= end).ToArray())];
        decimal[] lots = [.. coins.Select(c => (archive.Instrument(Binance.Key(c)) ?? throw new InvalidOperationException($"The catalog has no {c}.")).SizeIncrement.Value)];
        return Of([.. coins], bars, lots);
    }

    public static Market Of(string[] coins, IReadOnlyList<Bar>[] bars, decimal[] lots)
    {
        ArgumentNullException.ThrowIfNull(coins);
        ArgumentNullException.ThrowIfNull(bars);
        long[] days = [.. bars.SelectMany(b => b).Select(b => b.EventTime.Value).Distinct().Order()];
        Dictionary<long, int> row = days.Select((at, i) => (at, i)).ToDictionary(p => p.at, p => p.i);
        decimal[][] Table() => [.. days.Select(_ => new decimal[coins.Length])];
        (decimal[][] open, decimal[][] close, decimal[][] volume) = (Table(), Table(), Table());
        for (int c = 0; c < coins.Length; c++)
        {
            foreach (Bar bar in bars[c])
            {
                int t = row[bar.EventTime.Value];
                (open[t][c], close[t][c], volume[t][c]) = (bar.Open.Value, bar.Close.Value, bar.Volume.Value);
            }
        }

        return new Market(coins, days, open, close, volume, lots);
    }

    /// <summary>The same days with some of the coins.</summary>
    public Market Only(IReadOnlyList<int> coins)
    {
        ArgumentNullException.ThrowIfNull(coins);
        decimal[][] Pick(decimal[][] table) => [.. table.Select(r => coins.Select(c => r[c]).ToArray())];
        return new Market([.. coins.Select(c => Coins[c])], Days, Pick(Open), Pick(Close), Pick(Volume), [.. coins.Select(c => Lot[c])]);
    }

    /// <summary>Each coin's closes with the last one carried over days without a candle.</summary>
    public decimal[][] Carried()
    {
        decimal[][] table = [.. Close.Select(r => (decimal[])r.Clone())];
        for (int t = 1; t < table.Length; t++)
        {
            for (int c = 0; c < Coins.Length; c++)
            {
                table[t][c] = table[t][c] == 0m ? table[t - 1][c] : table[t][c];
            }
        }

        return table;
    }
}
