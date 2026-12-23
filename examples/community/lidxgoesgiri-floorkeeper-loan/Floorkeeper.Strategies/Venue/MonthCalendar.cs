using Bytex.Core.Model.Primitives;

namespace Floorkeeper.Strategies.Venue;

/// <summary>The days a monthly payment falls due, shared by the venue module that takes it and the strategy that saves up for it.</summary>
public static class MonthCalendar
{
    /// <summary>The first of the month at midnight UTC, <paramref name="month"/> months after the month of <paramref name="firstTick"/>.</summary>
    public static UnixNanos Due(UnixNanos firstTick, int month)
    {
        DateTimeOffset time = firstTick.ToDateTimeOffset();
        return UnixNanos.FromDateTimeOffset(new DateTimeOffset(time.Year, time.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(month));
    }
}
