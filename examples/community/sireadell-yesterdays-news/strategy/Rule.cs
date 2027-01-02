namespace Sireadell.YesterdaysNews;

/// <summary>Which coins are held.</summary>
public enum Mode
{
    /// <summary>The half that lost the most attention. The rule.</summary>
    Rule,

    /// <summary>The other half, which gained it. A control.</summary>
    Crowded,

    /// <summary>The half with the smallest gain in price over the same days. A control: is it only about losers?</summary>
    Losers,

    /// <summary>All coins in equal parts. A control.</summary>
    Everything,
}

/// <summary>
/// Measures attention as a coin's part of all the money traded, against its own habit. It holds the coins people have
/// stopped looking at and leaves the ones everybody is trading.
/// </summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>Days that count as now.</summary>
    public const int Now = 28;

    /// <summary>Days before those that count as the habit.</summary>
    public const int Habit = 180;

    public const int Every = 28;

    private readonly int _day = seed % Every;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        return history.Count >= Now + Habit && history.Today.DayNumber % Every == _day ? Shares(history) : null;
    }

    public double[] Shares(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        int n = history.Coins;
        if (mode == Mode.Everything)
        {
            return [.. Enumerable.Repeat(1.0 / n, n)];
        }

        double[] score = mode == Mode.Losers
            ? [.. Enumerable.Range(0, n).Select(c => history.Close(c) / history.Close(c, Now))]
            : Attention(history);
        double[] shares = new double[n];
        foreach (int coin in Enumerable.Range(0, n).OrderBy(c => mode == Mode.Crowded ? -score[c] : score[c]).ThenBy(c => c).Take(n / 2))
        {
            shares[coin] = 1.0 / (n / 2);
        }

        return shares;
    }

    /// <summary>A coin's part of all USDT traded now, divided by its part in the habit days. Above 1 it has gained attention.</summary>
    public static double[] Attention(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        double[] now = Parts(history, 0, Now), habit = Parts(history, Now, Habit);
        return [.. now.Zip(habit, (a, b) => b > 0 ? a / b : 1)];
    }

    /// <summary>The average over some days of each coin's part of that day's trading. Every day counts the same.</summary>
    private static double[] Parts(History history, int from, int days)
    {
        double[] parts = new double[history.Coins];
        for (int ago = from; ago < from + days; ago++)
        {
            double all = Enumerable.Range(0, history.Coins).Sum(c => history.At(c, ago).Volume);
            for (int c = 0; c < parts.Length && all > 0; c++)
            {
                parts[c] += history.At(c, ago).Volume / all / days;
            }
        }

        return parts;
    }
}
