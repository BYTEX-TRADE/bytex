namespace Sireadell.TwoMoods;

/// <summary>When the coins are held.</summary>
public enum Mode
{
    /// <summary>While the market is probably in its calm mood. The rule.</summary>
    Rule,

    /// <summary>While the last days swung less than the average of the window. A control.</summary>
    Plain,

    /// <summary>While the market is probably in its wild mood. A control.</summary>
    Opposite,

    /// <summary>All the time. A control.</summary>
    Everything,
}

/// <summary>What a market of two moods looks like: the average and the variance of each, and how likely each mood is to last a day.</summary>
public readonly record struct Moods(double CalmMean, double CalmVariance, double WildMean, double WildVariance, double CalmStays, double WildStays);

/// <summary>
/// A hidden Markov model with two moods (Hamilton, 1989). Nobody sees the mood. The model guesses it from the daily
/// changes, and it learns from the same changes what the moods are like, by the method of Baum and Welch.
/// </summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>Daily changes the model learns from.</summary>
    public const int Window = 300;

    /// <summary>Days in the plain control.</summary>
    public const int Short = 20;

    /// <summary>Rounds of learning.</summary>
    public const int Rounds = 60;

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
        double[] changes = Basket(history);
        bool hold = mode switch
        {
            Mode.Rule => CalmToday(changes, Learn(changes)) > 0.5,
            Mode.Opposite => CalmToday(changes, Learn(changes)) <= 0.5,
            Mode.Plain => changes[^Short..].Average(x => x * x) < changes.Average(x => x * x),
            _ => true,
        };
        return [.. Enumerable.Repeat(hold ? 1.0 / history.Coins : 0, history.Coins)];
    }

    /// <summary>Daily changes of all coins in equal parts, oldest first.</summary>
    public static double[] Basket(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return [.. Enumerable.Range(0, Window).Select(i => Enumerable.Range(0, history.Coins).Average(c => history.Return(c, Window - 1 - i)))];
    }

    /// <summary>Learns the moods. It starts from the same guess every time, so the same changes give the same answer.</summary>
    public static Moods Learn(double[] changes)
    {
        ArgumentNullException.ThrowIfNull(changes);
        int n = changes.Length;
        double mean = changes.Average();
        double variance = Math.Max(1e-10, changes.Average(x => (x - mean) * (x - mean)));
        double floor = variance / 100;
        Moods m = new(mean, variance / 2, mean, variance * 2, 0.95, 0.95);
        double[] back = new double[n];
        for (int round = 0; round < Rounds; round++)
        {
            (double[] calm, double[] scale) = Forward(changes, m);
            double[,] forward = new double[n, 2];
            double[,] later = new double[n, 2];
            later[n - 1, 0] = later[n - 1, 1] = 1;
            for (int t = 0; t < n; t++)
            {
                forward[t, 0] = calm[t];
                forward[t, 1] = 1 - calm[t];
            }

            double stayCalm = 0, leaveCalm = 0, stayWild = 0, leaveWild = 0;
            for (int t = n - 2; t >= 0; t--)
            {
                double nextCalm = Density(changes[t + 1], m.CalmMean, m.CalmVariance) * later[t + 1, 0] / scale[t + 1];
                double nextWild = Density(changes[t + 1], m.WildMean, m.WildVariance) * later[t + 1, 1] / scale[t + 1];
                later[t, 0] = (m.CalmStays * nextCalm) + ((1 - m.CalmStays) * nextWild);
                later[t, 1] = ((1 - m.WildStays) * nextCalm) + (m.WildStays * nextWild);
                stayCalm += forward[t, 0] * m.CalmStays * nextCalm;
                leaveCalm += forward[t, 0] * (1 - m.CalmStays) * nextWild;
                leaveWild += forward[t, 1] * (1 - m.WildStays) * nextCalm;
                stayWild += forward[t, 1] * m.WildStays * nextWild;
            }

            for (int t = 0; t < n; t++)
            {
                double a = forward[t, 0] * later[t, 0];
                double b = forward[t, 1] * later[t, 1];
                back[t] = a / (a + b);
            }

            double calmDays = Math.Max(1e-9, back.Sum());
            double wildDays = Math.Max(1e-9, n - calmDays);
            double calmMean = back.Zip(changes, (w, x) => w * x).Sum() / calmDays;
            double wildMean = back.Zip(changes, (w, x) => (1 - w) * x).Sum() / wildDays;
            m = new Moods(
                calmMean,
                Math.Max(floor, back.Zip(changes, (w, x) => w * (x - calmMean) * (x - calmMean)).Sum() / calmDays),
                wildMean,
                Math.Max(floor, back.Zip(changes, (w, x) => (1 - w) * (x - wildMean) * (x - wildMean)).Sum() / wildDays),
                Math.Clamp(stayCalm / Math.Max(1e-12, stayCalm + leaveCalm), 0.01, 0.99),
                Math.Clamp(stayWild / Math.Max(1e-12, stayWild + leaveWild), 0.01, 0.99));
        }

        // Calm is the mood that swings less, whatever the learning called it.
        return m.CalmVariance <= m.WildVariance ? m : new Moods(m.WildMean, m.WildVariance, m.CalmMean, m.CalmVariance, m.WildStays, m.CalmStays);
    }

    /// <summary>How likely the calm mood is on the last day, from that day and the ones before.</summary>
    public static double CalmToday(double[] changes, Moods moods) => Forward(changes, moods).Calm[^1];

    private static (double[] Calm, double[] Scale) Forward(double[] changes, Moods m)
    {
        double[] calm = new double[changes.Length];
        double[] scale = new double[changes.Length];
        double before = 0.5;
        for (int t = 0; t < changes.Length; t++)
        {
            double prior = t == 0 ? before : (before * m.CalmStays) + ((1 - before) * (1 - m.WildStays));
            double a = prior * Density(changes[t], m.CalmMean, m.CalmVariance);
            double b = (1 - prior) * Density(changes[t], m.WildMean, m.WildVariance);
            scale[t] = a + b;
            calm[t] = before = a / scale[t];
        }

        return (calm, scale);
    }

    // A trace is added so that a day far outside both moods still has a chance above zero.
    private static double Density(double x, double mean, double variance) =>
        (Math.Exp(-(x - mean) * (x - mean) / (2 * variance)) / Math.Sqrt(2 * Math.PI * variance)) + 1e-100;
}
