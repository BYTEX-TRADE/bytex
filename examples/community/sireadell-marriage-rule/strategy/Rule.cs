namespace Sireadell.MarriageRule;

/// <summary>How the day to buy and the day to sell are chosen.</summary>
public enum Mode
{
    /// <summary>Watch the first 37 % of the days, then take the first price better than all of those. The rule.</summary>
    Rule,

    /// <summary>The first day of each window. A control.</summary>
    Eager,

    /// <summary>The last day of each window. A control.</summary>
    Late,

    /// <summary>All coins all the time. A control.</summary>
    Everything,
}

/// <summary>
/// The secretary problem, also called the marriage problem. Time is cut in rounds of 90 days. In the first half of a
/// round a coin must be bought once, in the second half it must be sold once, and a price that was let go does not come back.
/// </summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>Days in each window.</summary>
    public const int Window = 45;

    /// <summary>Days that are only watched: 45 / e, rounded up.</summary>
    public const int Watch = 17;

    private const int Round = 2 * Window;

    private readonly int _turn = seed % Round;

    /// <summary>The share of each coin, or null on a day on which nothing changed.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        bool[] today = Held(history, 0);
        return history.Count == 1 || !today.SequenceEqual(Held(history, 1)) || (mode == Mode.Everything && Place(history.Today) % 7 == 0)
            ? [.. today.Select(h => h ? 1.0 / history.Coins : 0)]
            : null;
    }

    /// <summary>Which coins should be held after the close some days ago.</summary>
    public bool[] Held(History history, int ago)
    {
        ArgumentNullException.ThrowIfNull(history);
        return [.. Enumerable.Range(0, history.Coins).Select(c => mode == Mode.Everything || Held(history, c, ago))];
    }

    private bool Held(History history, int coin, int ago)
    {
        // Only closes of the running round matter: every coin is out when a round begins.
        List<(int Place, double Close)> round = [];
        int start = history.Day(ago).DayNumber - Place(history.Day(ago));
        for (int a = ago; a < history.Count && history.Day(a).DayNumber >= start; a++)
        {
            round.Add((Place(history.Day(a)), history.Close(coin, a)));
        }

        round.Reverse();
        bool bought = Taken([.. round.Where(r => r.Place < Window)], r => -r);
        bool sold = Taken([.. round.Where(r => r.Place >= Window).Select(r => (r.Place - Window, r.Close))], r => r);

        // The selling window only opens for a coin that had its full buying window in the history.
        return bought && !sold;
    }

    /// <summary>Whether a day of the window has been chosen by now. The score is higher for a better price.</summary>
    private bool Taken((int Place, double Close)[] days, Func<double, double> score)
    {
        if (mode == Mode.Eager)
        {
            return days.Length > 0;
        }

        double best = double.NegativeInfinity;
        foreach ((int place, double close) in days)
        {
            if (place >= Window - 1 || (mode == Mode.Rule && place >= Watch && score(close) > best))
            {
                return true;
            }

            best = place < Watch ? Math.Max(best, score(close)) : best;
        }

        return false;
    }

    private int Place(DateOnly day) => (((day.DayNumber - _turn) % Round) + Round) % Round;
}
