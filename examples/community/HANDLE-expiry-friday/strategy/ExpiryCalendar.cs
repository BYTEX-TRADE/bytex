namespace Bytex.Community.ExpiryFriday;

/// <summary>
/// The monthly options calendar, worked out from the date alone: contracts expire at 08:00 UTC on the last Friday of
/// each calendar month. Nothing is downloaded, so the same date always gives the same answer.
/// </summary>
public static class ExpiryCalendar
{
    /// <summary>The time of day, UTC, at which a monthly contract expires.</summary>
    public static readonly TimeSpan ExpiryTime = TimeSpan.FromHours(8);

    /// <summary>The monthly expiry of one calendar month.</summary>
    public static DateTimeOffset MonthlyExpiry(int year, int month)
    {
        DateTimeOffset day = new(year, month, DateTime.DaysInMonth(year, month), 0, 0, 0, TimeSpan.Zero);
        int back = ((int)day.DayOfWeek - (int)DayOfWeek.Friday + 7) % 7;
        return day.AddDays(-back) + ExpiryTime;
    }

    /// <summary>
    /// True from <paramref name="hoursBefore"/> before the monthly expiry up to, and not including, the expiry itself.
    /// </summary>
    /// <param name="now">The moment asked about.</param>
    /// <param name="hoursBefore">How long the window is. Zero means there is no window.</param>
    /// <param name="shiftDays">
    /// Moves the whole window this many days earlier. Zero is the real expiry. Any other value is a decoy: a window of
    /// the same length, once a month, that ends when no monthly contract does.
    /// </param>
    public static bool InWindow(DateTimeOffset now, int hoursBefore, int shiftDays)
    {
        if (hoursBefore == 0)
        {
            return false;
        }

        // A window moved up to four weeks earlier can belong to next month's expiry, or the one after that.
        DateTimeOffset utc = now.ToUniversalTime();
        DateTime month = new(utc.Year, utc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 0; i <= 2; i++)
        {
            DateTime m = month.AddMonths(i);
            DateTimeOffset end = MonthlyExpiry(m.Year, m.Month).AddDays(-shiftDays);
            if (utc >= end.AddHours(-hoursBefore) && utc < end)
            {
                return true;
            }
        }

        return false;
    }
}
