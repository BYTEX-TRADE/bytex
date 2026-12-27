using System.Globalization;
using Bytex.Core.Model.Instruments;
using Bytex.Data;

namespace Sireadell.ThereAndBack.Tool;

/// <summary>
/// Made-up candles for ten coins that do not exist, so the package runs without a network connection. Prices wander and
/// mostly come back, and one market ends half way. They say nothing about real markets.
/// </summary>
public static class Sample
{
    public static readonly string[] Coins = ["AAA", "BBB", "CCC", "DDD", "EEE", "FFF", "GGG", "HHH", "III", "JJJ"];

    private static readonly DateOnly Start = new(2019, 12, 31);

    public static int Run(Dictionary<string, string> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        MarketArchive catalog = Binance.NewCatalog(Program.Need(options, "catalog"));
        int days = Program.Number(options, "days", 800);
        DayCandle[][] all = Data(days, Program.Number(options, "seed", 1));
        for (int i = 0; i < all.Length; i++)
        {
            CurrencyPair pair = Pair(Coins[i]);
            catalog.WriteInstrumentsAsync([pair]).GetAwaiter().GetResult();
            catalog.WriteBarsAsync([.. all[i].Select(c => Binance.ToBar(pair, c))]).GetAwaiter().GetResult();
        }

        Program.Print($"{days} made-up days of {Coins.Length} made-up coins written to {catalog.RootPath}");
        return 0;
    }

    public static CurrencyPair Pair(string code) => Binance.Pair(code, 6, 4);

    public static DayCandle[][] Data(int days, int seed)
    {
        Random random = new(seed);
        double[] height = new double[Coins.Length];
        List<DayCandle>[] all = [.. Coins.Select(_ => new List<DayCandle>())];
        for (int day = 0; day < days; day++)
        {
            double shared = random.NextDouble() - 0.5;
            for (int i = 0; i < Coins.Length; i++)
            {
                double before = height[i];
                height[i] = (0.995 * before) + (0.09 * shared) + (0.09 * (random.NextDouble() - 0.5));
                if (i != 4 || day < days / 2)
                {
                    all[i].Add(Candle(day, Price(i, before), Price(i, height[i])));
                }
            }
        }

        return [.. all.Select(a => a.ToArray())];
    }

    public static DayCandle Candle(int day, decimal open, decimal close, decimal volume = 100_000_000m) =>
        new(Start.AddDays(day), open, Math.Max(open, close), Math.Min(open, close), close, volume, 0m, (6, 4));

    private static decimal Price(int coin, double height) => Math.Round((decimal)((coin + 1) * 3 * Math.Exp(height)), 6);
}
