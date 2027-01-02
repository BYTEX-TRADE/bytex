namespace Sireadell.SinceTheBreak;

/// <summary>How far back a coin is judged.</summary>
public enum Mode
{
    /// <summary>Back to the last likely break in its behaviour. The rule.</summary>
    Rule,

    /// <summary>Always the same number of days. A control.</summary>
    Fixed,

    /// <summary>As the rule, but the coin is held when it fell since the break. A control.</summary>
    Opposite,

    /// <summary>All coins all the time. A control.</summary>
    Everything,
}

/// <summary>
/// The change point method of Adams and MacKay (2007). Every day it weighs how long ago the coin last changed its
/// behaviour, for every possible number of days at once. Old days from before a break are no longer used.
/// </summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>Daily changes the method reads.</summary>
    public const int Window = 300;

    /// <summary>A break is expected about once in this many days. The fixed control looks back as far.</summary>
    public const int Expected = 100;

    private readonly int _week = seed % 7;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Count > Window && history.Today.DayNumber % 7 == _week ? Shares(history) : null;
    }

    public double[] Shares(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return [.. Enumerable.Range(0, history.Coins).Select(c => Hold(history, c) ? 1.0 / history.Coins : 0)];
    }

    private bool Hold(History history, int coin)
    {
        if (mode == Mode.Everything)
        {
            return true;
        }

        double[] changes = [.. Enumerable.Range(0, Window).Select(i => Math.Log(history.Close(coin, Window - 1 - i) / history.Close(coin, Window - i)))];
        int days = mode == Mode.Fixed ? Expected : SinceBreak(changes);
        double since = changes[^days..].Sum();
        return mode == Mode.Opposite ? since < 0 : since > 0;
    }

    /// <summary>The most likely number of days since the last break, at least one.</summary>
    public static int SinceBreak(double[] changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        int n = changes.Length;
        double size = Math.Sqrt(changes.Average(c => c * c));
        if (size == 0)
        {
            return n;
        }

        // For a stretch of r days: how likely the stretch is, and its count, average and spread so far. Before the first
        // day of a stretch a change is taken to be around zero and of the usual size, worth one day of evidence.
        double[] chance = [1];
        double[] mean = [0];
        double[] spread = [1];
        for (int t = 0; t < n; t++)
        {
            double x = changes[t] / size;
            double[] nextChance = new double[t + 2];
            double[] nextMean = new double[t + 2];
            double[] nextSpread = new double[t + 2];
            nextSpread[0] = 1;
            double total = 0;
            for (int r = 0; r <= t; r++)
            {
                // The day's change under a normal law whose average and variance are themselves uncertain: Student's t.
                double weight = r + 1;
                double free = r + 2;
                double scale = 2 * spread[r] * (weight + 1) / (free * weight);
                double off = x - mean[r];
                double fits = chance[r] * Ratio(r) / Math.Sqrt(scale) * Math.Pow(1 + (off * off / (free * scale)), -(free + 1) / 2);
                nextChance[r + 1] = fits * (1 - (1.0 / Expected));
                nextChance[0] += fits / Expected;
                nextMean[r + 1] = mean[r] + (off / (weight + 1));
                nextSpread[r + 1] = spread[r] + (weight * off * off / (2 * (weight + 1)));
                total += fits;
            }

            for (int r = 0; r <= t + 1; r++)
            {
                nextChance[r] /= total;
            }

            (chance, mean, spread) = (nextChance, nextMean, nextSpread);
        }

        int best = 1;
        for (int r = 2; r <= n; r++)
        {
            best = chance[r] > chance[best] ? r : best;
        }

        return best;
    }

    private static readonly double[] Ratios = MakeRatios();

    /// <summary>The constant of Student's t with r + 2 degrees of freedom.</summary>
    private static double Ratio(int r) => Ratios[r];

    private static double[] MakeRatios()
    {
        // G((v + 1) / 2) / (G(v / 2) sqrt(v pi)) for v = 2, 3, ... The ratio of the two gammas follows from the one two steps before.
        double[] gammas = new double[Window + 1];
        gammas[0] = Math.Sqrt(Math.PI) / 2;
        gammas[1] = 2 / Math.Sqrt(Math.PI);
        for (int i = 2; i < gammas.Length; i++)
        {
            double v = i;
            gammas[i] = gammas[i - 2] * ((v + 1) / 2) / (v / 2);
        }

        return [.. gammas.Select((g, i) => g / Math.Sqrt((i + 2) * Math.PI))];
    }
}
