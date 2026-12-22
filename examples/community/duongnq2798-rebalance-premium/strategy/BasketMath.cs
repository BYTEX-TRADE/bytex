namespace RebalancePremium;

/// <summary>
/// The arithmetic behind the weights. Returns are simple returns and the only function used beyond the four basic
/// operations is a square root, so the same prices give the same weights on every platform. Prices stay decimal; only
/// ratios become doubles.
/// </summary>
public static class BasketMath
{
    /// <summary>Crypto trades every day of the year.</summary>
    private const double DaysPerYear = 365d;

    /// <summary>Daily returns from daily closes, oldest first.</summary>
    public static double[] Returns(IReadOnlyList<decimal> closes)
    {
        ArgumentNullException.ThrowIfNull(closes);
        double[] returns = new double[closes.Count - 1];
        for (int i = 1; i < closes.Count; i++)
        {
            returns[i - 1] = (double)(closes[i] / closes[i - 1] - 1m);
        }

        return returns;
    }

    /// <summary>Annualised sample standard deviation of daily returns.</summary>
    public static double Volatility(IReadOnlyList<double> returns)
    {
        ArgumentNullException.ThrowIfNull(returns);
        double mean = returns.Average();
        double squares = 0d;
        foreach (double r in returns)
        {
            squares += (r - mean) * (r - mean);
        }

        return Math.Sqrt(squares / (returns.Count - 1) * DaysPerYear);
    }

    /// <summary>
    /// Volatility of the basket held at these weights: the deviation of the weighted return series, which equals the
    /// square root of w'Cw and so counts every correlation between the coins.
    /// </summary>
    public static double BasketVolatility(IReadOnlyList<double> weights, IReadOnlyList<double[]> returns)
    {
        ArgumentNullException.ThrowIfNull(weights);
        ArgumentNullException.ThrowIfNull(returns);
        double[] basket = new double[returns[0].Length];
        for (int coin = 0; coin < weights.Count; coin++)
        {
            for (int day = 0; day < basket.Length; day++)
            {
                basket[day] += weights[coin] * returns[coin][day];
            }
        }

        return Volatility(basket);
    }

    /// <summary>
    /// Weights proportional to one over volatility, none above <paramref name="cap"/>. What a capped coin gives up goes
    /// to the others in proportion; when every coin is at its cap the rest of the money stays in cash.
    /// </summary>
    public static double[] InverseVolatilityWeights(IReadOnlyList<double> volatilities, double cap)
    {
        ArgumentNullException.ThrowIfNull(volatilities);
        double[] raw = [.. volatilities.Select(v => v > 0d ? 1d / v : 0d)];
        double[] weights = new double[raw.Length];
        bool[] capped = new bool[raw.Length];
        double left = 1d;
        while (true)
        {
            double open = 0d;
            for (int i = 0; i < raw.Length; i++)
            {
                open += capped[i] ? 0d : raw[i];
            }

            bool again = false;
            double share = open > 0d ? left / open : 0d;
            for (int i = 0; i < raw.Length; i++)
            {
                if (!capped[i])
                {
                    weights[i] = raw[i] * share;
                }
            }

            for (int i = 0; i < raw.Length; i++)
            {
                if (!capped[i] && weights[i] > cap)
                {
                    weights[i] = cap;
                    capped[i] = true;
                    left -= cap;
                    again = true;
                }
            }

            if (!again)
            {
                return weights;
            }
        }
    }

    public static decimal Median(IEnumerable<decimal> values)
    {
        decimal[] sorted = [.. values.Order()];
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2m;
    }
}
