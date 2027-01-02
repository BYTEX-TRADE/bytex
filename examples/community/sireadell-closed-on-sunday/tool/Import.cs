using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Bytex.Core.Model.Instruments;
using Bytex.Data;

namespace Sireadell.ClosedOnSunday.Tool;

/// <summary>
/// <c>binance</c> builds the catalog of a run from <see cref="Archive"/>. Markets and months are fixed by the command and not by
/// what the archive holds on the day, so a rerun reads the same files.
/// </summary>
public static class Import
{
    public static int Run(Dictionary<string, string> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string[] symbols = Markets.Set(options.GetValueOrDefault("set", "all"));
        DateOnly from = Program.Month(options, "from", "2024-01");
        DateOnly to = Program.Month(options, "to", "2026-11");
        MarketArchive catalog = Markets.NewCatalog(Program.Need(options, "catalog"));
        using Archive archive = new(Program.Need(options, "out"), options.GetValueOrDefault("base"));
        List<MonthFile>[] read = [.. symbols.Select(_ => new List<MonthFile>())];
        Parallel.ForEachAsync(Enumerable.Range(0, symbols.Length), new ParallelOptions { MaxDegreeOfParallelism = 6 }, async (i, _) =>
        {
            for (DateOnly month = from; month <= to; month = month.AddMonths(1))
            {
                if (await archive.Month(symbols[i], month) is { } file)
                {
                    read[i].Add(file);
                }
            }
        }).GetAwaiter().GetResult();

        List<string> manifest = [];
        for (int i = 0; i < symbols.Length; i++)
        {
            (HourCandle[] candles, int twice) = InOrder(read[i].SelectMany(f => f.Candles));
            if (candles.Length == 0)
            {
                throw new InvalidOperationException($"{symbols[i]} has no candle in this period.");
            }

            CurrencyPair pair = Markets.Pair(symbols[i], candles.Max(c => c.Decimals.Price), candles.Max(c => c.Decimals.Size));
            catalog.WriteInstrumentsAsync([pair]).GetAwaiter().GetResult();
            catalog.WriteBarsAsync([.. candles.Select(c => Markets.ToBar(pair, c))]).GetAwaiter().GetResult();
            manifest.AddRange(read[i].Select(f => $"{f.Sha256}  {f.Name}"));
            long missing = candles[^1].Start - candles[0].Start + 1 - candles.Length;
            Program.Print($"{symbols[i],-9} {read[i].Count} files, {candles.Length} candles, {Markets.Stamp(candles[0].Start)} to {Markets.Stamp(candles[^1].Start + 1)}, {missing} hours missing, {candles.Count(c => c.Volume == 0m)} without a trade, {twice} written twice, fingerprint {Print(candles.Select(Text))}");
        }

        if (options.TryGetValue("list", out string? list))
        {
            File.WriteAllText(list, string.Join('\n', manifest) + "\n");
        }

        Program.Print($"{manifest.Count} monthly files match Binance's SHA-256, list fingerprint {Print(manifest)}; catalog written to {catalog.RootPath}");
        return 0;
    }

    /// <summary>The candles by time. The same candle written twice counts once; two different ones for one hour are an error.</summary>
    public static (HourCandle[] Candles, int Twice) InOrder(IEnumerable<HourCandle> candles)
    {
        HourCandle[] all = [.. candles.OrderBy(c => c.Start)];
        HourCandle[] once = [.. all.Distinct()];
        for (int i = 1; i < once.Length; i++)
        {
            if (once[i].Start == once[i - 1].Start)
            {
                throw new InvalidOperationException($"Two different candles carry the same hour, {Markets.Stamp(once[i].Start)}.");
            }
        }

        return (once, all.Length - once.Length);
    }

    private static string Text(HourCandle c) => string.Create(CultureInfo.InvariantCulture, $"{c.Start},{c.Open:G29},{c.High:G29},{c.Low:G29},{c.Close:G29},{c.Volume:G29}");

    private static string Print(IEnumerable<string> lines) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))))[..16];
}
