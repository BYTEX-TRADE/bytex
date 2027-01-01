namespace Astrorehan.CrowdedLongs;

/// <summary>Turns coin histories into one day's portfolio. It has no clock, account or orders, so tests can call it directly.</summary>
public static class Ranking
{
    /// <summary>
    /// Signed weights that sum to one on the long side and to minus one on the short side. Empty when there are not
    /// enough coins to rank.
    /// </summary>
    public static IReadOnlyDictionary<string, double> Weights(IEnumerable<CoinHistory> coins, int day, CrowdedLongsConfig config)
    {
        List<CoinHistory> universe = coins
            .Select(coin => (Coin: coin, Turnover: coin.AverageTurnover(day, config.UniverseDays)))
            .Where(x => !double.IsNaN(x.Turnover))
            .OrderByDescending(x => x.Turnover)
            .ThenBy(x => x.Coin.Symbol, StringComparer.Ordinal)
            .Take(config.UniverseSize)
            .Select(x => x.Coin)
            .ToList();

        Dictionary<string, List<double>> ranks = [];
        foreach (CrowdRatio ratio in Enum.GetValues<CrowdRatio>())
        {
            Dictionary<string, double> crowding = [];
            foreach (CoinHistory coin in universe)
            {
                double value = coin.Crowding(ratio, day, config.RecentDays, config.RecentNeeded, config.BaselineDays, config.BaselineNeeded);
                if (!double.IsNaN(value))
                {
                    crowding[coin.Symbol] = value;
                }
            }

            if (crowding.Count < config.MinimumRanked)
            {
                continue;
            }

            foreach ((string symbol, double rank) in PercentileRanks(crowding))
            {
                if (!ranks.TryGetValue(symbol, out List<double>? list))
                {
                    ranks[symbol] = list = [];
                }

                list.Add(rank);
            }
        }

        // Least crowded first. Equal scores are settled by name so that a rerun cannot differ.
        List<CoinHistory> ordered = universe
            .Where(coin => ranks.ContainsKey(coin.Symbol))
            .OrderBy(coin => Math.Round(ranks[coin.Symbol].Average(), 12))
            .ThenByDescending(coin => coin.Symbol, StringComparer.Ordinal)
            .ToList();
        if (ordered.Count < 3 * config.PerSide)
        {
            return new Dictionary<string, double>();
        }

        Dictionary<string, double> weights = [];
        AddSide(ordered.Take(config.PerSide), 1);
        AddSide(ordered.TakeLast(config.PerSide), -1);
        return weights;

        void AddSide(IEnumerable<CoinHistory> side, int sign)
        {
            List<(string Symbol, double Inverse)> members = side
                .Select(coin => (coin.Symbol, 1 / coin.Volatility(day, config.VolatilityDays, config.VolatilityNeeded)))
                .Where(x => double.IsFinite(x.Item2))
                .ToList();
            double total = members.Sum(x => x.Inverse);
            foreach ((string symbol, double inverse) in members)
            {
                weights[symbol] = sign * inverse / total;
            }
        }
    }

    /// <summary>Ranks from just above 0 to 1. Equal values share their average rank.</summary>
    public static IReadOnlyDictionary<string, double> PercentileRanks(IReadOnlyDictionary<string, double> values)
    {
        double[] sorted = [.. values.Values.Order()];
        return values.ToDictionary(x => x.Key, x =>
        {
            int first = Array.IndexOf(sorted, x.Value);
            int last = Array.LastIndexOf(sorted, x.Value);
            return (((first + last) / 2.0) + 1) / sorted.Length;
        });
    }
}
