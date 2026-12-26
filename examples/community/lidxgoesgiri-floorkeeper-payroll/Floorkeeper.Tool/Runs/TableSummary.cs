using System.Globalization;

namespace Floorkeeper.Tool.Runs;

/// <summary>What the runs of a table came to, per coin and per group of coins, worked out from its rows and nothing else.</summary>
internal static class TableSummary
{
    public const string Header = "group,setting,runs,liquidated,below_zero,mean,median,worst_tenth,better_off_percent";

    private static readonly string[] _mainCoins = ["BTC", "ETH", "BNB", "SOL"];

    /// <summary>
    /// The money left is a share of <paramref name="startingBalance"/>. A tenth of the runs ended with <c>worst_tenth</c> or less, and
    /// <c>better_off_percent</c> of them with more than the same run with the other setting.
    /// </summary>
    public static IReadOnlyList<string> Rows(IEnumerable<string> table, decimal startingBalance)
    {
        Pair[] pairs = [.. from month in table.Select(row => row.Split(',')).GroupBy(row => (Coin: row[0], Opened: row[1]))
                           where month.All(row => row[^1].Length == 0)
                           select new Pair(month.Key.Coin, month.Key.Opened, Read(month, "guard", startingBalance), Read(month, "none", startingBalance))];
        string[] coins = [.. pairs.Select(pair => pair.Coin).Distinct()];
        List<(string Name, string[] Coins)> groups = [.. coins.Select(coin => (coin, new[] { coin }))];
        if (_mainCoins.All(coins.Contains))
        {
            groups.Add((string.Join(' ', _mainCoins), _mainCoins));
            groups.Add(("other coins", [.. coins.Except(_mainCoins)]));
            groups.Add(("all coins", coins));
        }
        else if (coins.Length > 1)
        {
            groups.Add(($"all {coins.Length} coins", coins));
        }

        List<string> rows = [];
        foreach ((string ending, string since) in new[] { ("", ""), (" since 2023", "2023") })
        {
            foreach ((string name, string[] members) in groups)
            {
                Pair[] chosen = [.. pairs.Where(pair => members.Contains(pair.Coin) && string.CompareOrdinal(pair.Opened, since) >= 0)];
                if (chosen.Length > 0)
                {
                    rows.Add(Row($"{name}{ending},guard", chosen, pair => pair.With, pair => pair.Without));
                    rows.Add(Row($"{name}{ending},none", chosen, pair => pair.Without, pair => pair.With));
                }
            }
        }

        return rows;
    }

    private static string Row(string key, Pair[] pairs, Func<Pair, Outcome> mine, Func<Pair, Outcome> other)
    {
        decimal[] shares = [.. pairs.Select(pair => mine(pair).Share).Order()];
        int count = shares.Length;
        return string.Create(CultureInfo.InvariantCulture, $"{key},{count},{pairs.Count(pair => mine(pair).IsLiquidated)},{pairs.Count(pair => mine(pair).IsBelowZero)}")
            + string.Create(CultureInfo.InvariantCulture, $",{shares.Average():0.00},{(shares[(count - 1) / 2] + shares[count / 2]) / 2m:0.00},{shares[(count - 1) / 10]:0.00}")
            + string.Create(CultureInfo.InvariantCulture, $",{100m * pairs.Count(pair => mine(pair).Share > other(pair).Share) / count:0.0}");
    }

    private static Outcome Read(IEnumerable<string[]> month, string setting, decimal startingBalance)
    {
        string[] row = month.Single(row => row[2] == setting);
        return new Outcome(row[3].Length > 0, row[4].Length > 0, decimal.Parse(row[5], CultureInfo.InvariantCulture) / startingBalance);
    }

    /// <summary>One coin and one month, run with the guard and without it.</summary>
    private sealed record Pair(string Coin, string Opened, Outcome With, Outcome Without);

    private sealed record Outcome(bool IsLiquidated, bool IsBelowZero, decimal Share);
}
