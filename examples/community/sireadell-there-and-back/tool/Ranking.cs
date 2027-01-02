using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Sireadell.ThereAndBack.Tool;

/// <summary>
/// The coins by their USDT volume in the 92 days before a date, from files of those days only. It decides which coins a
/// run holds, so it uses nothing that was not known on that date.
/// </summary>
public static partial class Ranking
{
    public const int VolumeDays = 92;
    public const int ListedDays = 90;

    /// <summary>Dollars, other currencies, gold, and coins that stand for another coin. They do not travel on their own.</summary>
    private static readonly HashSet<string> NotCoins = new(StringComparer.Ordinal)
    {
        "USDC", "BUSD", "TUSD", "USDP", "PAX", "DAI", "FDUSD", "USDS", "USDSB", "SUSD", "UST", "USTC", "USD1", "BFUSD", "RLUSD", "XUSD", "USDE", "FRAX", "RWUSD", "DUSD", "U",
        "EUR", "GBP", "AUD", "BKRW", "AEUR", "EURI", "KGST", "PAXG", "WBTC", "BETH", "WBETH", "BNSOL",
    };

    private static readonly HashSet<string> EndLikeLeveraged = new(StringComparer.Ordinal) { "JUP", "SUPER", "SYRUP", "PUMP" };

    [GeneratedRegex("(UP|DOWN|BULL|BEAR)$")]
    private static partial Regex Leveraged();

    /// <summary>Why a coin is left out whatever its volume, or null.</summary>
    public static string? Excluded(string code) => NotCoins.Contains(code)
        ? "not a coin of its own"
        : Leveraged().IsMatch(code) && !EndLikeLeveraged.Contains(code) ? "leveraged token" : null;

    public static int Run(Dictionary<string, string> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        DateOnly before = Program.Date(options, "before");
        DateOnly first = before.AddDays(-VolumeDays);
        using Archive archive = new(Program.Need(options, "out"), options.GetValueOrDefault("base"));
        string[] symbols = [.. File.ReadAllLines(Program.Need(options, "symbols")).Select(l => l.Trim()).Where(l => l.EndsWith("USDT", StringComparison.Ordinal) && l.All(char.IsAscii)).Order(StringComparer.Ordinal)];
        List<(string Code, decimal Volume, string? Out, string Files)> rows = [];
        Lock guard = new();
        Parallel.ForEachAsync(symbols, new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (symbol, _) =>
        {
            string code = symbol[..^4];
            List<MonthFile> files = [];
            for (DateOnly month = new(first.Year, first.Month, 1); month < before; month = month.AddMonths(1))
            {
                if (await archive.Month(symbol, month) is { } file)
                {
                    files.Add(file);
                }
            }

            DayCandle[] days = [.. files.SelectMany(f => f.Candles).Where(c => c.Day >= first && c.Day < before)];
            if (days.Length == 0)
            {
                return;
            }

            string? reason = Excluded(code)
                ?? (days.Max(d => d.Day) < before.AddDays(-1) ? "no longer traded" : days.Min(d => d.Day) > before.AddDays(-ListedDays) ? "listed for less than 90 days" : null);
            lock (guard)
            {
                rows.Add((code, days.Sum(d => d.Turnover), reason, string.Join(' ', files.Select(f => f.Sha256))));
            }
        }).GetAwaiter().GetResult();

        StringBuilder text = new("rank,coin,volume_usdt,left_out_because,sha256_of_files\n");
        int rank = 0;
        foreach ((string code, decimal volume, string? reason, string files) in rows.OrderByDescending(r => r.Volume).ThenBy(r => r.Code, StringComparer.Ordinal))
        {
            string place = reason is null ? (++rank).ToString(CultureInfo.InvariantCulture) : "";
            text.Append(CultureInfo.InvariantCulture, $"{place},{code},{volume:0},{reason},{files}\n");
        }

        File.WriteAllText(Program.Need(options, "csv"), text.ToString());
        Program.Print($"{rows.Count} coins with candles from {first:yyyy-MM-dd} to {before.AddDays(-1):yyyy-MM-dd}, {rank} of them in the ranking");
        return 0;
    }

    /// <summary>The first coins of a saved ranking.</summary>
    public static string[] Top(string csv, int count) =>
        [.. File.ReadAllLines(csv).Skip(1).Select(l => l.Split(',')).Where(f => f[0].Length > 0).Take(count).Select(f => f[1])];
}
