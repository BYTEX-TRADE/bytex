namespace Sireadell.StrangeDays;

/// <summary>When the coins are held.</summary>
public enum Mode
{
    /// <summary>All coins, except after stretches in which they moved in unusual ways. The rule.</summary>
    Rule,

    /// <summary>All coins, except after stretches in which they moved a lot. A control.</summary>
    Size,

    /// <summary>All coins, but only after unusual stretches. A control.</summary>
    Opposite,

    /// <summary>All coins all the time. A control.</summary>
    Everything,
}

/// <summary>
/// Measures how unusual a day was for all coins at once: the squared Mahalanobis distance of its changes from the
/// days before it. A day can be strange with small moves, if coins that go together went apart.
/// </summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>Days that say what is usual.</summary>
    public const int Usual = 100;

    /// <summary>Days in a stretch.</summary>
    public const int Stretch = 10;

    /// <summary>Earlier stretches today's is compared with, one ending each day.</summary>
    public const int Compared = 180;

    /// <summary>The last stretch is strange when it is above this part of the earlier ones.</summary>
    public const double High = 0.75;

    /// <summary>Candles needed for a decision.</summary>
    public const int Needed = Usual + Stretch + Compared + 1;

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
        bool hold = mode == Mode.Everything || Unusual(history, mode == Mode.Size) == (mode == Mode.Opposite);
        return [.. Enumerable.Repeat(hold ? 1.0 / history.Coins : 0, history.Coins)];
    }

    /// <summary>Whether the last stretch scores above three quarters of the earlier ones.</summary>
    public static bool Unusual(History history, bool sizeOnly)
    {
        ArgumentNullException.ThrowIfNull(history);
        double[] day = [.. Enumerable.Range(0, Stretch + Compared).Select(ago => sizeOnly ? Size(history, ago) : Strangeness(history, ago))];
        double[] stretch = [.. Enumerable.Range(0, Compared + 1).Select(ago => day.Skip(ago).Take(Stretch).Average())];
        return stretch.Skip(1).Count(s => s < stretch[0]) > High * Compared;
    }

    /// <summary>The average squared change of the coins on one day.</summary>
    public static double Size(History history, int ago)
    {
        ArgumentNullException.ThrowIfNull(history);
        return Enumerable.Range(0, history.Coins).Average(c => history.Return(c, ago) * history.Return(c, ago));
    }

    /// <summary>The squared distance of one day's changes from the usual, in units of the usual. Only earlier days say what is usual.</summary>
    public static double Strangeness(History history, int ago)
    {
        ArgumentNullException.ThrowIfNull(history);
        int n = history.Coins;
        double[][] moves = [.. Enumerable.Range(0, n).Select(c => Enumerable.Range(ago + 1, Usual).Select(a => history.Return(c, a)).ToArray())];
        double[] mean = [.. moves.Select(m => m.Average())];
        double[,] cov = new double[n, n];
        for (int a = 0; a < n; a++)
        {
            for (int b = 0; b <= a; b++)
            {
                double sum = 0;
                for (int i = 0; i < Usual; i++)
                {
                    sum += (moves[a][i] - mean[a]) * (moves[b][i] - mean[b]);
                }

                // A trace on the diagonal keeps the sum solvable when two coins were twins.
                cov[a, b] = (sum / (Usual - 1)) + (a == b ? 1e-9 : 0);
            }
        }

        return Distance(cov, [.. Enumerable.Range(0, n).Select(c => history.Return(c, ago) - mean[c])]);
    }

    /// <summary>x' C^-1 x by a Cholesky split of C, of which only the lower half is read.</summary>
    public static double Distance(double[,] cov, double[] x)
    {
        ArgumentNullException.ThrowIfNull(cov);
        ArgumentNullException.ThrowIfNull(x);
        int n = x.Length;
        double[,] low = new double[n, n];
        double[] y = new double[n];
        for (int a = 0; a < n; a++)
        {
            double rest = x[a];
            for (int b = 0; b <= a; b++)
            {
                double sum = cov[a, b];
                for (int k = 0; k < b; k++)
                {
                    sum -= low[a, k] * low[b, k];
                }

                if (a == b)
                {
                    low[a, a] = Math.Sqrt(sum);
                }
                else
                {
                    low[a, b] = sum / low[b, b];
                    rest -= low[a, b] * y[b];
                }
            }

            y[a] = rest / low[a, a];
        }

        return y.Sum(v => v * v);
    }
}
