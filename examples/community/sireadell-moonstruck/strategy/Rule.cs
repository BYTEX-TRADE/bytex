namespace Sireadell.Moonstruck;

/// <summary>Which half of the lunar month the coins are held in.</summary>
public enum Mode
{
    /// <summary>The half around the new moon. The rule.</summary>
    Rule,

    /// <summary>The half around the full moon. A control.</summary>
    Full,

    /// <summary>The half in which the moon grows. A control.</summary>
    Growing,

    /// <summary>All the time. A control.</summary>
    Everything,
}

/// <summary>Holds coins by the phase of the moon and nothing else.</summary>
public sealed class Rule(Mode mode, int seed)
{
    /// <summary>The average time from one new moon to the next, in days.</summary>
    public const double Month = 29.530588853;

    // The new moon of 6 January 2000, 18:14 UTC.
    private static readonly double Known = new DateOnly(2000, 1, 6).DayNumber + ((18 + (14 / 60.0)) / 24);

    private readonly int _week = seed % 7;

    /// <summary>The share of each coin, or null on a day without a decision. It decides when its half begins or ends, and once a week.</summary>
    public double[]? Decide(History history)
    {
        ArgumentNullException.ThrowIfNull(history);
        DateOnly day = history.Today;
        bool hold = Hold(day);
        return hold != Hold(day.AddDays(-1)) || day.DayNumber % 7 == _week
            ? [.. Enumerable.Repeat(hold ? 1.0 / history.Coins : 0, history.Coins)]
            : null;
    }

    private bool Hold(DateOnly day)
    {
        // The day is over when the rule decides, so the phase is the one at its end.
        double phase = Phase(day.DayNumber + 1);
        return mode switch
        {
            Mode.Rule => phase is < 0.25 or >= 0.75,
            Mode.Full => phase is >= 0.25 and < 0.75,
            Mode.Growing => phase < 0.5,
            _ => true,
        };
    }

    /// <summary>From 0 at the new moon over 0.5 at the full moon to 1. The time is in days on the scale of DateOnly.DayNumber.</summary>
    public static double Phase(double time)
    {
        double months = (time - Known) / Month;
        return months - Math.Floor(months);
    }
}
