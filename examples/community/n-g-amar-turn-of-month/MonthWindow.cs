namespace NGAmar.TurnOfMonth;

/// <summary>
/// The holding window around a month end, in UTC. With no shift it opens at 00:00 on the last calendar day of
/// a month and closes <c>holdDays</c> later. A shift moves the whole window, which is how the placebo runs
/// apply the same rules to every other part of the month.
/// </summary>
public static class MonthWindow
{
    /// <summary>The window containing <paramref name="at"/> (start inclusive, end exclusive), or null.</summary>
    public static (DateTime Start, DateTime End)? Containing(DateTime at, int shiftDays, int holdDays)
    {
        DateTime month = new(at.Year, at.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int offset = -2; offset <= 1; offset++)
        {
            DateTime start = month.AddMonths(offset + 1).AddDays(shiftDays - 1);
            DateTime end = start.AddDays(holdDays);
            if (at >= start && at < end)
            {
                return (start, end);
            }
        }

        return null;
    }
}
