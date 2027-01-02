namespace Sireadell.ClosedOnSunday;

/// <summary>Which of the two moments buys.</summary>
public enum Pick
{
    /// <summary>Sunday if the price is below Friday's, otherwise Monday. The rule.</summary>
    Rule,

    /// <summary>Always the first moment. A control.</summary>
    Sunday,

    /// <summary>Always the second moment. A control.</summary>
    Monday,
}

/// <summary>What an hour of the week is for.</summary>
public enum Moment
{
    None,

    /// <summary>Friday 21:00 UTC. The last price before the home market shuts.</summary>
    FridayPrice,

    /// <summary>Sunday 20:00. The price that is compared with Friday's.</summary>
    SundayPrice,

    /// <summary>Sunday 21:00. The first moment to buy.</summary>
    First,

    /// <summary>Monday 09:00. The second moment to buy.</summary>
    Second,
}

/// <summary>The whole rule, without an exchange. All hours are UTC, in summer and in winter.</summary>
public static class WeekendRule
{
    /// <summary>1 January 1970 was a Thursday, so the first Friday 21:00 came 45 hours after it began.</summary>
    private const long FirstFriday = 45;

    private const long Week = 7 * 24;

    /// <param name="hour">Full hours since 1970.</param>
    /// <param name="shiftDays">Days by which the week is moved.</param>
    /// <param name="delayHours">Hours by which both purchases are moved.</param>
    public static Moment At(long hour, int shiftDays = 0, int delayHours = 0)
    {
        long since = (((hour - FirstFriday - (24L * shiftDays)) % Week) + Week) % Week;
        return since switch
        {
            0 => Moment.FridayPrice,
            47 => Moment.SundayPrice,
            _ when since == 48 + delayHours => Moment.First,
            _ when since == 60 + delayHours => Moment.Second,
            _ => Moment.None,
        };
    }

    /// <summary>
    /// Whether to buy at the first moment. A price that is not known, because the market did not trade in that hour, means
    /// waiting for Monday. So does an unchanged price.
    /// </summary>
    public static bool BuysFirst(Pick pick, decimal? friday, decimal? sunday) => pick switch
    {
        Pick.Sunday => true,
        Pick.Monday => false,
        _ => sunday < friday,
    };
}
