namespace Sireadell.OneBigTrade;

/// <summary>When the coins are held.</summary>
public enum Mode
{
    /// <summary>All coins, while they still move on their own more than usual. The rule.</summary>
    Rule,

    /// <summary>All coins, while they swing less than usual. A control.</summary>
    Loud,

    /// <summary>All coins, while they move as one more than usual. A control.</summary>
    Opposite,

    /// <summary>All coins all the time. A control.</summary>
    Everything,
}

/// <summary>
/// Measures how much of the movement of all coins is one shared movement: the largest eigenvalue of their
/// correlations, as a part of the whole. One twelfth would be no link at all, and one would be a single trade.
/// </summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>Daily changes behind each measure.</summary>
    public const int Window = 60;

    /// <summary>Earlier days today's measure is compared with.</summary>
    public const int Compared = 180;

    /// <summary>Candles needed for a decision.</summary>
    public const int Needed = Window + Compared + 1;

    private readonly int _week = seed % 7;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Count >= Needed && history.Today.DayNumber % 7 == _week ? Shares(history) : null;
    }

    public double[] Shares(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        bool hold = mode == Mode.Everything || High(history, mode == Mode.Loud) == (mode == Mode.Opposite);
        return [.. Enumerable.Repeat(hold ? 1.0 / history.Coins : 0, history.Coins)];
    }

    /// <summary>Whether today's measure is above at least half of the earlier ones.</summary>
    public static bool High(History history, bool loud)
    {
        ArgumentNullException.ThrowIfNull(history);
        double today = loud ? Loudness(history, 0) : Shared(history, 0);
        int below = Enumerable.Range(1, Compared).Count(ago => (loud ? Loudness(history, ago) : Shared(history, ago)) < today);
        return below * 2 > Compared;
    }

    /// <summary>The average variance of the coins over the window that ends some days ago.</summary>
    public static double Loudness(History history, int ago)
    {
        ArgumentNullException.ThrowIfNull(history);
        return Enumerable.Range(0, history.Coins).Average(c => Variance(Moves(history, c, ago)));
    }

    /// <summary>The part of all movement that is one shared movement.</summary>
    public static double Shared(History history, int ago)
    {
        ArgumentNullException.ThrowIfNull(history);
        int n = history.Coins;
        double[][] z = [.. Enumerable.Range(0, n).Select(c => Standard(Moves(history, c, ago)))];
        double[,] link = new double[n, n];
        for (int a = 0; a < n; a++)
        {
            for (int b = a; b < n; b++)
            {
                double sum = 0;
                for (int i = 0; i < Window; i++)
                {
                    sum += z[a][i] * z[b][i];
                }

                link[a, b] = link[b, a] = a == b ? 1 : sum / Window;
            }
        }

        return Largest(link) / n;
    }

    /// <summary>The largest eigenvalue of a matrix of correlations, by multiplying until the direction stands still.</summary>
    public static double Largest(double[,] link)
    {
        ArgumentNullException.ThrowIfNull(link);
        int n = link.GetLength(0);

        // An uneven start, so it is not square to the answer by accident.
        double[] v = [.. Enumerable.Range(0, n).Select(i => 1 + (0.01 * i))];
        double value = 0;
        for (int step = 0; step < 10_000; step++)
        {
            double[] next = [.. Enumerable.Range(0, n).Select(a => Enumerable.Range(0, n).Sum(b => link[a, b] * v[b]))];
            double length = Math.Sqrt(next.Sum(x => x * x));
            v = [.. next.Select(x => x / length)];
            if (Math.Abs(length - value) < 1e-12)
            {
                return length;
            }

            value = length;
        }

        return value;
    }

    private static double[] Moves(History history, int coin, int ago) => [.. Enumerable.Range(ago, Window).Select(a => history.Return(coin, a))];

    private static double Variance(double[] x)
    {
        double mean = x.Average();
        return x.Average(v => (v - mean) * (v - mean));
    }

    private static double[] Standard(double[] x)
    {
        double mean = x.Average();
        double dev = Math.Sqrt(Variance(x));
        return [.. x.Select(v => dev > 0 ? (v - mean) / dev : 0)];
    }
}
