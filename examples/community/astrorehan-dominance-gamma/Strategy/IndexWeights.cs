namespace Astrorehan.DominanceGamma;

/// <summary>
/// Recovers what the index holds. It is a sum of weight x BTC price / coin price, so its hourly return is the weighted sum of the
/// returns of those ratios. The weights are the non-negative ones that explain the returns best (least squares).
/// </summary>
public static class IndexWeights
{
    /// <summary>Weight by symbol, or none when there is too little data. Reads hours up to midnight before <paramref name="day"/>.</summary>
    public static SortedDictionary<string, double>? Recover(PriceHistory index, PriceHistory numerator, IEnumerable<PriceHistory> coins, int day, DominanceGammaConfig config)
    {
        int midnight = day * 24;
        int[] hours = [.. Enumerable.Range(midnight - config.FitHours + 1, config.FitHours).Where(h => index.Growth(h) is not null && numerator.Growth(h) is not null)];
        PriceHistory[] candidates = [.. coins
            .Select(coin => (Coin: coin, Turnover: coin.Turnover(day - 1, config.TurnoverDays, config.TurnoverNeeded)))
            .Where(x => x.Turnover is not null)
            .OrderByDescending(x => x.Turnover)
            .ThenBy(x => x.Coin.Symbol, StringComparer.Ordinal)
            .Take(config.Candidates)
            .Select(x => x.Coin)
            .Where(coin => hours.All(h => coin.Growth(h) is not null))];
        if (hours.Length <= config.FitNeeded * config.FitHours || candidates.Length == 0)
        {
            return null;
        }

        double[] target = [.. hours.Select(h => index.Growth(h)!.Value - 1d)];
        double[][] ratios = [.. candidates.Select(coin => hours.Select(h => (numerator.Growth(h)!.Value / coin.Growth(h)!.Value) - 1d).ToArray())];
        double[] weights = NonNegativeLeastSquares(ratios, target);
        SortedDictionary<string, double> kept = new(StringComparer.Ordinal);
        for (int i = 0; i < weights.Length; i++)
        {
            if (weights[i] >= config.MinimumWeight)
            {
                kept[candidates[i].Symbol] = weights[i];
            }
        }

        return kept;
    }

    /// <summary>Improves one weight at a time until none moves. The problem is convex, so this ends at the only minimum.</summary>
    internal static double[] NonNegativeLeastSquares(double[][] columns, double[] target)
    {
        int n = columns.Length;
        double[] weights = new double[n];
        double[] pull = [.. columns.Select(x => Dot(x, target))];
        double[][] products = [.. columns.Select(x => columns.Select(y => Dot(x, y)).ToArray())];
        for (int round = 0; round < 100_000; round++)
        {
            double largestMove = 0d;
            for (int i = 0; i < n; i++)
            {
                if (products[i][i] <= 0d)
                {
                    continue;
                }

                double better = Math.Max(0d, weights[i] + ((pull[i] - Dot(products[i], weights)) / products[i][i]));
                largestMove = Math.Max(largestMove, Math.Abs(better - weights[i]));
                weights[i] = better;
            }

            if (largestMove < 1e-12)
            {
                break;
            }
        }

        return weights;
    }

    private static double Dot(double[] a, double[] b)
    {
        double sum = 0d;
        for (int i = 0; i < a.Length; i++)
        {
            sum += a[i] * b[i];
        }

        return sum;
    }
}
