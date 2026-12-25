using Bytex.Core.Model.Primitives;
using Floorkeeper.Strategies.Floor;

namespace Floorkeeper.Tests.Floor;

public sealed class CheckClockTests
{
    [Fact]
    public void Checks_start_at_once_and_then_fall_on_every_fourth_hour()
    {
        CheckClock clock = new(everyHours: 4);

        Assert.Equal([2, 4, 8, 12, 16, 20, 24], RunThrough(clock, Enumerable.Range(2, 23)));
    }

    [Fact]
    public void Missing_hour_moves_the_check_to_the_next_pair()
    {
        CheckClock clock = new(everyHours: 4);

        // 04:00 has no pair of candles, so 05:00 takes its check and 08:00 is on time again.
        Assert.Equal([0, 5, 8], RunThrough(clock, [0, 1, 2, 3, 5, 6, 7, 8, 9]));
    }

    [Fact]
    public void A_postponed_check_stays_due()
    {
        CheckClock clock = new(everyHours: 4);
        clock.LastCheck = Hour(0);

        Assert.False(clock.IsDue(Hour(3)));
        Assert.True(clock.IsDue(Hour(4)));
        Assert.True(clock.IsDue(Hour(4)));
        Assert.True(clock.IsDue(Hour(5)));
    }

    /// <summary>Feeds the hours in order and returns those that ran a check.</summary>
    private static List<int> RunThrough(CheckClock clock, IEnumerable<int> hours)
    {
        List<int> ran = [];
        foreach (int hour in hours)
        {
            if (clock.IsDue(Hour(hour)))
            {
                clock.LastCheck = Hour(hour);
                ran.Add(hour);
            }
        }

        return ran;
    }

    private static UnixNanos Hour(int hour) => UnixNanos.Parse("2025-10-01T00:00:00Z").Add(TimeSpan.FromHours(hour));
}
