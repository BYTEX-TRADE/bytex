namespace Sireadell.WhoLeads;

/// <summary>Whose last week decides.</summary>
public enum Mode
{
    /// <summary>All coins, each weighted by how much the others follow it. The rule.</summary>
    Rule,

    /// <summary>All coins with the same weight. A control.</summary>
    Average,

    /// <summary>The first coin alone, which is BTC. A control.</summary>
    First,

    /// <summary>All coins in equal parts, all the time. A control.</summary>
    Everything,
}

/// <summary>
/// Ranks coins the way a search engine ranks pages. A coin is followed when others tend to do today what it did
/// yesterday, and it counts for more when its followers are followed too. The leaders' last week decides for all.
/// </summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>Days over which following is measured.</summary>
    public const int Window = 90;

    /// <summary>Days of the leaders' move that decides.</summary>
    public const int Move = 7;

    /// <summary>The share of rank that is passed on; the rest is spread evenly, as in the original PageRank.</summary>
    public const double Damping = 0.85;

    private readonly int _week = seed % 7;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Count > Window + 1 && history.Today.DayNumber % 7 == _week ? Shares(history) : null;
    }

    public double[] Shares(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        int n = history.Coins;
        double[] say = mode switch
        {
            Mode.Rule => Rank(Following(history)),
            Mode.First => [1, .. new double[n - 1]],
            _ => [.. Enumerable.Repeat(1.0 / n, n)],
        };
        double move = say.Select((s, c) => s * ((history.Close(c) / history.Close(c, Move)) - 1)).Sum();
        return [.. Enumerable.Repeat(mode == Mode.Everything || move > 0 ? 1.0 / n : 0, n)];
    }

    /// <summary>
    /// Row i, column j: how much coin i follows coin j, the correlation of i today with j yesterday. Below zero counts as
    /// not following, and no coin follows itself.
    /// </summary>
    public static double[,] Following(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        int n = history.Coins;
        double[][] r = [.. Enumerable.Range(0, n).Select(c => Enumerable.Range(0, Window + 1).Select(ago => history.Return(c, Window - ago)).ToArray())];
        double[,] follows = new double[n, n];
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                follows[i, j] = i == j ? 0 : Math.Max(0, Correlation(r[i][1..], r[j][..^1]));
            }
        }

        return follows;
    }

    /// <summary>PageRank: each coin hands its rank to those it follows, in proportion.</summary>
    public static double[] Rank(double[,] follows)
    {
        ArgumentNullException.ThrowIfNull(follows);
        int n = follows.GetLength(0);
        double[] rank = [.. Enumerable.Repeat(1.0 / n, n)];
        double[] sums = [.. Enumerable.Range(0, n).Select(i => Enumerable.Range(0, n).Sum(j => follows[i, j]))];
        for (int round = 0; round < 100; round++)
        {
            double[] next = new double[n];
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++)
                {
                    // A coin that follows nobody gives its rank to all alike.
                    next[j] += rank[i] * (sums[i] > 0 ? follows[i, j] / sums[i] : 1.0 / n);
                }
            }

            rank = [.. next.Select(x => ((1 - Damping) / n) + (Damping * x))];
        }

        return rank;
    }

    private static double Correlation(double[] a, double[] b)
    {
        double x = a.Average(), y = b.Average(), ab = 0, aa = 0, bb = 0;
        for (int i = 0; i < a.Length; i++)
        {
            ab += (a[i] - x) * (b[i] - y);
            aa += (a[i] - x) * (a[i] - x);
            bb += (b[i] - y) * (b[i] - y);
        }

        return aa > 0 && bb > 0 ? ab / Math.Sqrt(aa * bb) : 0;
    }
}
