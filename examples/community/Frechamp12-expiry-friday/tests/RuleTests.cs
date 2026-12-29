using System.Globalization;

namespace Bytex.Community.ExpiryFriday.Tests;

public sealed class RuleTests
{
    private static DateTimeOffset At(string text) =>
        DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    // Dates read off a wall calendar, not computed: a month ending on a Friday, on the day before one, a leap February
    // and a December whose last Friday is Christmas Day.
    [Theory]
    [InlineData(2019, 5, "2019-05-31T08:00Z")]
    [InlineData(2020, 2, "2020-02-28T08:00Z")]
    [InlineData(2020, 4, "2020-04-24T08:00Z")]
    [InlineData(2024, 2, "2024-02-23T08:00Z")]
    [InlineData(2026, 12, "2026-12-25T08:00Z")]
    public void Expiry_is_the_last_Friday_at_eight(int year, int month, string expected) =>
        Assert.Equal(At(expected), ExpiryCalendar.MonthlyExpiry(year, month));

    [Theory]
    [InlineData("2024-03-27T07:00Z", false)]
    [InlineData("2024-03-27T08:00Z", true)]
    [InlineData("2024-03-29T07:00Z", true)]
    [InlineData("2024-03-29T08:00Z", false)]
    public void Window_covers_48_hours_and_ends_at_the_expiry(string now, bool inside) =>
        Assert.Equal(inside, ExpiryCalendar.InWindow(At(now), 48, 0));

    [Fact]
    public void A_decoy_a_week_early_misses_the_real_window()
    {
        Assert.True(ExpiryCalendar.InWindow(At("2024-03-21T12:00Z"), 48, 7));
        Assert.False(ExpiryCalendar.InWindow(At("2024-03-28T12:00Z"), 48, 7));
    }

    [Fact]
    public void A_decoy_can_belong_to_next_months_expiry()
    {
        // The May 2024 expiry is on the 31st. Moved 27 days earlier, it ends on the 4th; June's (28th) ends on the 1st.
        Assert.True(ExpiryCalendar.InWindow(At("2024-05-03T12:00Z"), 48, 27));
        Assert.True(ExpiryCalendar.InWindow(At("2024-05-31T12:00Z"), 48, 27));
    }

    [Fact]
    public void Every_shift_steps_aside_equally_often()
    {
        for (int shift = 0; shift <= 27; shift++)
        {
            int hours = 0;
            for (DateTimeOffset t = At("2023-01-31T00:00Z"); t < At("2023-01-31T00:00Z").AddDays(364); t = t.AddHours(1))
            {
                hours += ExpiryCalendar.InWindow(t, 48, shift) ? 1 : 0;
            }

            Assert.InRange(hours, 11 * 48, 13 * 48);
        }
    }

    [Fact]
    public void Zero_hours_turns_the_calendar_off() =>
        Assert.False(ExpiryCalendar.InWindow(At("2024-03-29T07:00Z"), 0, 0));

    [Fact]
    public void Trend_is_unknown_until_enough_days_then_compares_with_the_average()
    {
        DailyTrend trend = new(3);
        trend.Update(At("2024-01-02T00:00Z"), 10m);
        trend.Update(At("2024-01-03T00:00Z"), 10m);
        Assert.Null(trend.IsUp);
        trend.Update(At("2024-01-04T00:00Z"), 13m); // average 11
        Assert.True(trend.IsUp);
        trend.Update(At("2024-01-04T01:00Z"), 1m); // inside the day: nothing changes
        Assert.True(trend.IsUp);
        trend.Update(At("2024-01-05T00:00Z"), 9m); // 10, 13, 9: average 10.67
        Assert.False(trend.IsUp);
    }

    [Fact]
    public void A_missing_midnight_candle_uses_the_days_last_close()
    {
        DailyTrend trend = new(2);
        trend.Update(At("2024-01-02T00:00Z"), 10m);
        trend.Update(At("2024-01-02T22:00Z"), 14m);
        Assert.Null(trend.IsUp);
        trend.Update(At("2024-01-03T02:00Z"), 5m); // the first candle after the gap closes the day before at 14
        Assert.True(trend.IsUp);
    }
}
