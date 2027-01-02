namespace Sireadell.CountTheRecords;

/// <summary>Which coins are held.</summary>
public enum Mode
{
    /// <summary>Coins that set more record highs than a coin toss would. The rule.</summary>
    Rule,

    /// <summary>As many coins as the rule holds, but those that rose the most over the same days. A control.</summary>
    Climb,

    /// <summary>Coins that set more record lows than a coin toss would. A control.</summary>
    Lows,

    /// <summary>All coins in equal parts. A control.</summary>
    Everything,
}

/// <summary>
/// Counts how often a coin closed above all its earlier closes of the window. For a price without direction that count
/// has a known distribution, whatever the size of its moves, so "too many records" needs no estimate of volatility.
/// </summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>Daily steps in the window.</summary>
    public const int Window = 100;

    /// <summary>A coin counts when a directionless price would set as many records at most this often.</summary>
    public const double Rare = 0.10;

    private static readonly int Enough = Threshold(Window, Rare);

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
        int n = history.Coins;
        bool[] hold = [.. Enumerable.Range(0, n).Select(c => mode == Mode.Everything || Records(history, c, lows: mode == Mode.Lows) >= Enough)];
        if (mode == Mode.Climb)
        {
            int count = hold.Count(h => h);
            int[] best = [.. Enumerable.Range(0, n).OrderByDescending(c => history.Close(c) / history.Close(c, Window)).ThenBy(c => c).Take(count)];
            hold = [.. Enumerable.Range(0, n).Select(best.Contains)];
        }

        // Each coin has its own twelfth. What does not qualify stays in dollars.
        return [.. hold.Select(h => h ? 1.0 / n : 0)];
    }

    /// <summary>Closes above every earlier close of the window. The first close of the window is the first record.</summary>
    public static int Records(History history, int coin, bool lows = false)
    {
        ArgumentNullException.ThrowIfNull(history);
        double best = history.Close(coin, Window);
        int count = 1;
        for (int ago = Window - 1; ago >= 0; ago--)
        {
            double close = history.Close(coin, ago);
            if (lows ? close < best : close > best)
            {
                best = close;
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// The chance of exactly m records in n steps of a price without direction: C(2n - m + 1, n) / 2^(2n - m + 1)
    /// (Majumdar and Ziff, 2008). It holds for steps of any size, as long as up and down are equally likely.
    /// </summary>
    public static double Chance(int m, int n)
    {
        if (m < 1 || m > n + 1)
        {
            return 0;
        }

        int top = (2 * n) - m + 1;
        double log = -top * Math.Log(2);
        for (int i = 1; i <= n; i++)
        {
            log += Math.Log(top - n + i) - Math.Log(i);
        }

        return Math.Exp(log);
    }

    /// <summary>The smallest count that comes up with at most the given chance.</summary>
    public static int Threshold(int n, double rare)
    {
        double tail = 0;
        int m = n + 1;
        while (tail + Chance(m, n) <= rare)
        {
            tail += Chance(m, n);
            m--;
        }

        return m + 1;
    }
}
