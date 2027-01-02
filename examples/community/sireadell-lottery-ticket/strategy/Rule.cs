namespace Sireadell.LotteryTicket;

/// <summary>Which coins are held.</summary>
public enum Mode
{
    /// <summary>The half of the coins whose best single day was the smallest. The rule.</summary>
    Rule,

    /// <summary>The other half: the coins with the biggest single day. A control.</summary>
    Tickets,

    /// <summary>The half with the smallest daily swings of any kind. A control: is it only about calm coins?</summary>
    Calm,

    /// <summary>All coins in equal parts. A control.</summary>
    Everything,
}

/// <summary>
/// People overpay for a chance at a jackpot. So every four weeks this drops the half of the coins that just showed the
/// biggest one-day jump and holds the other half in equal parts.
/// </summary>
public sealed class Rule(Mode mode, int seed)
{
    public const int Window = 28;
    public const int Every = 28;

    private readonly int _seed = seed;

    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        if (history.Count <= Window || history.Today.DayNumber % Every != _seed % Every)
        {
            return null;
        }

        if (mode == Mode.Everything)
        {
            return [.. Enumerable.Repeat(1.0 / history.Coins, history.Coins)];
        }

        double[] score = [.. Enumerable.Range(0, history.Coins).Select(c => mode == Mode.Calm ? Swing(history, c) : BestDay(history, c))];
        int[] order = [.. Enumerable.Range(0, history.Coins).OrderBy(c => mode == Mode.Tickets ? -score[c] : score[c]).ThenBy(c => c)];
        int half = history.Coins / 2;
        double[] shares = new double[history.Coins];
        foreach (int coin in order[..half])
        {
            shares[coin] = 1.0 / half;
        }

        return shares;
    }

    /// <summary>The largest gain of one day within the window.</summary>
    public static double BestDay(History history, int coin)
    {
        ArgumentNullException.ThrowIfNull(history);
        return Enumerable.Range(0, Window).Max(ago => history.Return(coin, ago));
    }

    /// <summary>The standard deviation of the daily changes within the window.</summary>
    public static double Swing(History history, int coin)
    {
        ArgumentNullException.ThrowIfNull(history);
        double[] r = [.. Enumerable.Range(0, Window).Select(ago => history.Return(coin, ago))];
        double mean = r.Average();
        return Math.Sqrt(r.Sum(x => (x - mean) * (x - mean)) / (Window - 1));
    }
}
