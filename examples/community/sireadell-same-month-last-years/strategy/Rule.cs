namespace Sireadell.SameMonthLastYears;

/// <summary>Which coins are held.</summary>
public enum Mode
{
    /// <summary>Coins that did best in the same month of earlier years. The rule.</summary>
    Rule,

    /// <summary>Coins that did best in all the other months of earlier years. A control.</summary>
    Others,

    /// <summary>Coins that did worst in the same month of earlier years. A control.</summary>
    Worst,

    /// <summary>All coins in equal parts. A control.</summary>
    Everything,
}

/// <summary>Ranks the coins by what they did in this calendar month in earlier years. The seed only settles ties.</summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>The share of each coin, or null on a day without a decision.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        DateOnly next = history.Today.AddDays(1);
        return next.Day == 1 && Changes(history, 0, next.Month, same: true).Length > 0 ? Shares(history) : null;
    }

    public double[] Shares(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        int n = history.Coins;
        if (mode == Mode.Everything)
        {
            return [.. Enumerable.Repeat(1.0 / n, n)];
        }

        int month = history.Today.AddDays(1).Month;
        int take = n / 3;
        double sign = mode == Mode.Worst ? 1 : -1;
        int[] held = [.. Enumerable.Range(0, n).OrderBy(c => sign * Changes(history, c, month, mode != Mode.Others).Average()).ThenBy(c => (c + seed) % n).Take(take)];
        return [.. Enumerable.Range(0, n).Select(c => held.Contains(c) ? 1.0 / take : 0)];
    }

    /// <summary>
    /// The change of a coin over each finished month that is this calendar month, or over each that is not. From the
    /// first open of the month to its last close. Months the history holds only in part are left out.
    /// </summary>
    public static double[] Changes(History history, int coin, int month, bool same)
    {
        ArgumentNullException.ThrowIfNull(history);
        List<double> changes = [];
        double open = 0;
        for (int ago = history.Count - 1; ago >= 0; ago--)
        {
            DateOnly day = history.Day(ago);
            if (day.Day == 1)
            {
                open = history.At(coin, ago).Open;
            }

            bool last = ago == 0 ? day.AddDays(1).Day == 1 : history.Day(ago - 1).Month != day.Month;
            if (last && open > 0 && day.Month == month == same)
            {
                changes.Add((history.Close(coin, ago) / open) - 1);
            }

            open = last ? 0 : open;
        }

        return [.. changes];
    }
}
