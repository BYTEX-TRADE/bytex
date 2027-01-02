namespace Sireadell.LeastWobble;

/// <summary>How the account is split.</summary>
public enum Mode
{
    /// <summary>The mix of coins that would have moved least as a whole. The rule.</summary>
    Rule,

    /// <summary>Each coin by how calm it is alone, blind to which coins move together. A control.</summary>
    Alone,

    /// <summary>All coins in equal parts. A control.</summary>
    Everything,
}

/// <summary>The long-only minimum variance mix of Markowitz, from daily changes and nothing else.</summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>Daily changes behind each estimate.</summary>
    public const int Window = 120;

    /// <summary>Days between decisions.</summary>
    public const int Every = 28;

    private readonly int _turn = seed % Every;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Count > Window && history.Today.DayNumber % Every == _turn ? Shares(history) : null;
    }

    public double[] Shares(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        int n = history.Coins;
        if (mode == Mode.Everything)
        {
            return [.. Enumerable.Repeat(1.0 / n, n)];
        }

        double[,] cov = Covariance(history);
        if (mode == Mode.Rule)
        {
            return Calmest(cov);
        }

        double[] calm = [.. Enumerable.Range(0, n).Select(c => 1 / Math.Max(cov[c, c], 1e-12))];
        double sum = calm.Sum();
        return [.. calm.Select(c => c / sum)];
    }

    /// <summary>Which coins move, and which move together, over the window.</summary>
    public static double[,] Covariance(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        int n = history.Coins;
        double[][] moves = [.. Enumerable.Range(0, n).Select(c => Enumerable.Range(0, Window).Select(ago => history.Return(c, ago)).ToArray())];
        double[] mean = [.. moves.Select(m => m.Average())];
        double[,] cov = new double[n, n];
        for (int a = 0; a < n; a++)
        {
            for (int b = a; b < n; b++)
            {
                double sum = 0;
                for (int i = 0; i < Window; i++)
                {
                    sum += (moves[a][i] - mean[a]) * (moves[b][i] - mean[b]);
                }

                cov[a, b] = cov[b, a] = sum / (Window - 1);
            }
        }

        return cov;
    }

    /// <summary>
    /// Shares from 0 that add up to 1 and have the least variance. Money moves from the held coin that adds the most
    /// risk to the coin that adds the least, by the best amount, until all held coins add the same.
    /// </summary>
    public static double[] Calmest(double[,] cov)
    {
        ArgumentNullException.ThrowIfNull(cov);
        int n = cov.GetLength(0);
        double[] share = [.. Enumerable.Repeat(1.0 / n, n)];
        for (int step = 0; step < 100_000; step++)
        {
            double[] risk = [.. Enumerable.Range(0, n).Select(a => Enumerable.Range(0, n).Sum(b => cov[a, b] * share[b]))];
            int from = Enumerable.Range(0, n).Where(c => share[c] > 0).MaxBy(c => risk[c]);
            int to = Enumerable.Range(0, n).MinBy(c => risk[c]);
            double gap = risk[from] - risk[to];
            double bend = cov[from, from] + cov[to, to] - (2 * cov[from, to]);
            if (gap <= 1e-9 * Math.Abs(risk[from]) || bend <= 0)
            {
                break;
            }

            double move = Math.Min(share[from], gap / bend);
            share[to] += move;
            share[from] = move == share[from] ? 0 : share[from] - move;
        }

        return share;
    }
}
