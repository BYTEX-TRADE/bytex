namespace Sireadell.MakeTheCase;

/// <summary>When a coin is judged.</summary>
public enum Mode
{
    /// <summary>As soon as the evidence is strong enough, and not before. The rule.</summary>
    Rule,

    /// <summary>After a fixed number of days, by whichever side is ahead. A control.</summary>
    Clock,

    /// <summary>As the rule, but the coin is held when the evidence says it falls. A control.</summary>
    Against,

    /// <summary>All coins all the time. A control.</summary>
    Everything,
}

/// <summary>
/// The sequential test of Wald (1945). Two claims stand against each other: the coin drifts up, or it drifts down as
/// fast. Each day adds evidence for one. A verdict falls when one side is nine times as likely, and then a new trial starts.
/// </summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>The drift each side claims, as a part of the coin's usual daily swing.</summary>
    public const double Drift = 0.1;

    /// <summary>Days that say how large the usual swing is.</summary>
    public const int Usual = 60;

    /// <summary>Days of a trial in the control by the clock: about what the rule needs when there is no drift at all.</summary>
    public const int Fixed = 121;

    /// <summary>One side has won when it is this many times as likely: an error of one in ten allowed on each side.</summary>
    public static readonly double Enough = Math.Log(9);

    private readonly int _week = seed % 7;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Count > Usual + 1 && history.Today.DayNumber % 7 == _week ? Shares(history) : null;
    }

    public double[] Shares(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        int n = history.Coins;
        return [.. Enumerable.Range(0, n).Select(c => mode == Mode.Everything
            || Verdict(Evidence(history, c), mode == Mode.Clock) == (mode == Mode.Against ? -1 : 1) ? 1.0 / n : 0)];
    }

    /// <summary>
    /// What each day adds, oldest first: the log of how much more likely its change is under an upward drift than under
    /// a downward one. For normal changes of spread s that is 2 * drift * change / s.
    /// </summary>
    public static double[] Evidence(History history, int coin)
    {
        ArgumentNullException.ThrowIfNull(history);
        int days = history.Count - 1 - Usual;
        double[] evidence = new double[Math.Max(0, days)];
        for (int i = 0; i < days; i++)
        {
            int ago = days - 1 - i;
            double square = Enumerable.Range(ago + 1, Usual).Average(a => history.Return(coin, a) * history.Return(coin, a));
            evidence[i] = square > 0 ? 2 * Drift * history.Return(coin, ago) / Math.Sqrt(square) : 0;
        }

        return evidence;
    }

    /// <summary>The last verdict: 1 for up, -1 for down, 0 when no trial has ended yet.</summary>
    public static int Verdict(double[] evidence, bool clock)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        int verdict = 0;
        int days = 0;
        double sum = 0;
        foreach (double day in evidence)
        {
            sum += day;
            days++;
            if (clock ? days == Fixed : Math.Abs(sum) >= Enough)
            {
                verdict = Math.Sign(sum);
                sum = 0;
                days = 0;
            }
        }

        return verdict;
    }
}
