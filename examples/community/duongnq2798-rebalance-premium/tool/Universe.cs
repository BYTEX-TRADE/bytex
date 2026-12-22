using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;

namespace RebalancePremium.Tool;

/// <summary>
/// Rebuilds the coin lists of backtest.json from the archive: of ALL its USDT pairs, delisted ones included, those with
/// the largest traded value in October, November and December of the year before. A pair needs a monthly file for all
/// three months, which leaves out coins that were listed or renamed during the quarter; those that would otherwise have
/// made the list are printed. An audit; no other command needs it.
/// </summary>
internal static partial class Universe
{
    private const string Listing = "https://s3-ap-northeast-1.amazonaws.com/data.binance.vision?delimiter=/&prefix=";
    private const string Klines = "data/spot/monthly/klines/";
    private const int FirstMonth = 10;
    private const int Months = 3;
    private const int Size = 12;

    /// <summary>Tokens that follow a currency or gold: they have nothing to rebalance.</summary>
    private static readonly HashSet<string> Pegged = new(StringComparer.Ordinal)
    {
        "AEUR", "AUD", "BFUSD", "BUSD", "DAI", "EUR", "EURI", "FDUSD", "GBP", "PAX", "PAXG", "RLUSD", "SUSD", "TUSD", "USD1", "USDC", "USDE", "USDP", "USDS",
        "USDSB", "UST", "USTC", "XUSD",
    };

    public static async Task<int> CheckAsync(string backtest, string cache, CancellationToken ct)
    {
        Directory.CreateDirectory(cache);
        using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(1) };
        HashSet<string> coins = [.. (await ListAsync(http, Klines, ct).ConfigureAwait(false)).Where(p => p.EndsWith("USDT/", StringComparison.Ordinal)).Select(p => p[Klines.Length..^"USDT/".Length])];
        coins.RemoveWhere(c => Pegged.Contains(c) || IsLeveraged(c, coins));
        Console.WriteLine($"{coins.Count} USDT pairs, now reading their monthly candles");

        ParallelOptions six = new() { MaxDegreeOfParallelism = Archive.Connections, CancellationToken = ct };
        ConcurrentBag<string> files = [];
        await Parallel.ForEachAsync(coins, six, async (coin, token) =>
        {
            foreach (string key in await ListAsync(http, $"{Klines}{coin}USDT/1mo/", token).ConfigureAwait(false))
            {
                files.Add(key);
            }
        }).ConfigureAwait(false);

        IReadOnlyList<(DateOnly From, string[] Members)> periods = Study.Universe(backtest);
        ConcurrentDictionary<(string Coin, int Year), (decimal Value, int Months)> traded = new();
        var monthly = files.Select(f => MonthlyFile().Match(f)).Where(m => m.Success)
            .Select(m => (Key: m.Value, Coin: m.Groups["coin"].Value, Year: int.Parse(m.Groups["year"].Value, CultureInfo.InvariantCulture), Month: int.Parse(m.Groups["month"].Value, CultureInfo.InvariantCulture)))
            .Where(f => f.Month >= FirstMonth && periods.Any(p => p.From.Year == f.Year + 1));
        await Parallel.ForEachAsync(monthly, six, async (file, token) =>
        {
            string zip = Path.Combine(cache, Path.GetFileName(file.Key));
            await Archive.SaveAsync(http, "https://data.binance.vision/" + file.Key, zip, token).ConfigureAwait(false);
            decimal value = decimal.Parse(Archive.Lines(File.OpenRead(zip)).Last().Split(',')[7], CultureInfo.InvariantCulture);
            traded.AddOrUpdate((file.Coin, file.Year), (value, 1), (_, sum) => (sum.Value + value, sum.Months + 1));
        }).ConfigureAwait(false);

        bool same = true;
        foreach ((DateOnly from, string[] members) in periods)
        {
            var ranked = traded.Where(t => t.Key.Year == from.Year - 1).OrderByDescending(t => t.Value.Value).Select(t => (Pair: t.Key.Coin + "USDT", t.Value.Months)).ToList();
            string[] chosen = [.. ranked.Where(r => r.Months == Months).Take(Size).Select(r => r.Pair)];
            string[] young = [.. ranked.Take(Size).Where(r => r.Months < Months).Select(r => r.Pair)];
            bool equal = chosen.SequenceEqual(members);
            same &= equal;
            Console.WriteLine($"{(equal ? "PASS" : "FAIL")} {from.Year}: {string.Join(' ', chosen)}{(young.Length > 0 ? $" (left out, not traded in all three months: {string.Join(' ', young)})" : "")}");
        }

        return same ? 0 : 1;
    }

    /// <summary>BTCUP, BTCDOWN, BULL and the like, but not a coin that merely ends in these letters, such as JUP.</summary>
    private static bool IsLeveraged(string coin, HashSet<string> coins) => new[] { "UP", "DOWN", "BULL", "BEAR" }
        .Any(s => coin == s || (coin.EndsWith(s, StringComparison.Ordinal) && coins.Contains(coin[..^s.Length])));

    /// <summary>Every directory and file directly under a prefix; the service returns a thousand at a time.</summary>
    private static async Task<List<string>> ListAsync(HttpClient http, string prefix, CancellationToken ct)
    {
        List<string> found = [];
        string marker = "";
        while (true)
        {
            string url = Listing + Uri.EscapeDataString(prefix) + (marker.Length > 0 ? "&marker=" + Uri.EscapeDataString(marker) : "");
            string page = System.Text.Encoding.UTF8.GetString(await Archive.GetAsync(http, url, ct).ConfigureAwait(false));
            string[] entries = [.. Entry().Matches(page).Select(m => m.Groups["key"].Value)];
            found.AddRange(entries);
            if (!page.Contains("<IsTruncated>true", StringComparison.Ordinal))
            {
                return found;
            }

            marker = entries.Max(StringComparer.Ordinal)!;
        }
    }

    [GeneratedRegex("<(?:CommonPrefixes><Prefix|Contents><Key)>(?<key>[^<]+)<")]
    private static partial Regex Entry();

    [GeneratedRegex(@"^.*/(?<coin>[^/]+)USDT-1mo-(?<year>\d{4})-(?<month>\d\d)\.zip$")]
    private static partial Regex MonthlyFile();
}
