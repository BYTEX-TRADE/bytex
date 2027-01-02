namespace Sireadell.ExpiryRelease;

/// <summary>Which week of the month the coins are held.</summary>
public enum Mode
{
    /// <summary>The seven days after the monthly options expire. The rule.</summary>
    Rule,

    /// <summary>The seven days that lead up to it. A control.</summary>
    Before,

    /// <summary>The seven days that begin a week after it. A control.</summary>
    Later,

    /// <summary>All the time. A control.</summary>
    Everything,
}

/// <summary>Monthly options on Bitcoin and Ether expire on the last Friday of the month, at 08:00 UTC.</summary>
public sealed class Rule
{
    private readonly Mode _mode;

    /// <summary>The calendar decides everything, so the seed changes nothing.</summary>
    public Rule(Mode mode, int seed)
    {
        _mode = mode;
        _ = seed;
    }

    /// <summary>The share of each coin, or null on a day without a decision. Weeks begin and end at the close of a Friday.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        DateOnly day = history.Today;
        if (day.DayOfWeek != DayOfWeek.Friday)
        {
            return null;
        }

        bool hold = _mode switch
        {
            Mode.Rule => IsExpiry(day),
            Mode.Before => IsExpiry(day.AddDays(7)),
            Mode.Later => IsExpiry(day.AddDays(-7)),
            _ => true,
        };
        return [.. Enumerable.Repeat(hold ? 1.0 / history.Coins : 0, history.Coins)];
    }

    /// <summary>Whether a day is the last Friday of its month.</summary>
    public static bool IsExpiry(DateOnly day) => day.DayOfWeek == DayOfWeek.Friday && day.AddDays(7).Month != day.Month;
}
