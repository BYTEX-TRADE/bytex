namespace Sireadell.Moonstruck.Tests;

public sealed class RuleTests
{
    private static double At(int year, int month, int day, int hour, int minute) => new DateOnly(year, month, day).DayNumber + ((hour + (minute / 60.0)) / 24);

    // Solar eclipses happen at a new moon and lunar ones at a full moon, so their dates check the phase.
    [Theory]
    [InlineData(2020, 12, 14, 16, 17, 0.0)]
    [InlineData(2021, 12, 4, 7, 43, 0.0)]
    [InlineData(2024, 4, 8, 18, 21, 0.0)]
    [InlineData(2026, 8, 12, 17, 37, 0.0)]
    [InlineData(2022, 11, 8, 11, 2, 0.5)]
    [InlineData(2025, 3, 14, 6, 55, 0.5)]
    public void The_phase_fits_known_eclipses_within_seventeen_hours(int year, int month, int day, int hour, int minute, double phase)
    {
        double off = Math.Abs(Rule.Phase(At(year, month, day, hour, minute)) - phase);
        Assert.True(Math.Min(off, 1 - off) * Rule.Month * 24 < 17);
    }

    [Fact]
    public void New_and_full_halves_share_the_month_without_overlap()
    {
        DateOnly first = new(2021, 1, 1);
        int both = 0, none = 0, newHalf = 0;
        for (int i = 0; i < 2953; i++)
        {
            bool a = Held(Mode.Rule, first.AddDays(i));
            bool b = Held(Mode.Full, first.AddDays(i));
            both += a && b ? 1 : 0;
            none += !a && !b ? 1 : 0;
            newHalf += a ? 1 : 0;
        }

        Assert.Equal(0, both);
        Assert.Equal(0, none);
        Assert.InRange(newHalf, 1470, 1483);
    }

    [Fact]
    public void It_holds_at_the_new_moon_and_not_at_the_full_moon()
    {
        Assert.True(Held(Mode.Rule, new DateOnly(2024, 4, 8)));
        Assert.False(Held(Mode.Rule, new DateOnly(2025, 3, 14)));
        Assert.True(Held(Mode.Full, new DateOnly(2025, 3, 14)));
    }

    [Fact]
    public void Between_changes_it_decides_once_a_week()
    {
        DateOnly first = new(2021, 1, 1);
        int decisions = Enumerable.Range(0, 2953).Count(i => Decide(Mode.Everything, first.AddDays(i)) is not null);
        Assert.InRange(decisions, 421, 422);
    }

    private static double[]? Decide(Mode mode, DateOnly day)
    {
        History history = new(2);
        history.Add(day, [Market.Make(1, 1), Market.Make(1, 1)]);
        return new Rule(mode, 1).Decide(history);
    }

    /// <summary>What the rule holds on a day: its last decision, looking back at most a week.</summary>
    private static bool Held(Mode mode, DateOnly day) => Enumerable.Range(0, 7).Select(i => Decide(mode, day.AddDays(-i))).First(d => d is not null)![0] > 0;
}
