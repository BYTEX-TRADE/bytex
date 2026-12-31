namespace ExitPilot.Tests;

public sealed class PayoutLineTests
{
    private static readonly IReadOnlyList<LineReading> Line = Lists.ReadLine(Repository.List("payout-line.csv"));
    private static readonly IReadOnlyList<ExitEntry> Exits = Lists.ReadExits(Repository.List("exits.csv"));

    [Fact]
    public void Picks_the_validator_of_27_October_2025()
    {
        Pick pick = Choose(Line, "2025-10-27");
        Assert.Equal(1321833, pick.Validator);
        Assert.Equal("2025-12-10 18:06:04", Lists.Utc(pick.Expected));
        Assert.Equal(3, PayoutLine.Margin(Exits.First(e => e.Day == "2025-10-27").Asked, pick.Unlock));
    }

    [Fact]
    public void Nothing_after_the_exit_changes_the_pick_or_the_expected_day()
    {
        foreach (IGrouping<string, ExitEntry> day in Exits.GroupBy(e => e.Day))
        {
            long asked = day.First().Asked;
            List<LineReading> cut = [.. Line.Where(r => r.Time <= asked)];
            List<LineReading> wrong = [.. cut, .. Line.Where(r => r.Time > asked).Select(r => r with { First = 1, Last = 2 })];
            Pick expected = Choose(Line, day.Key);
            Assert.Equal(expected, Choose(cut, day.Key));
            Assert.Equal(expected, Choose(wrong, day.Key));
        }
    }

    [Fact]
    public void A_validator_that_was_never_paid_comes_after_the_highest_number()
    {
        long now = Exits[0].Asked;
        PayoutLine line = new(Line, now);
        int highest = Line.Where(r => r.Time <= now).Max(r => r.Last);
        Assert.InRange(line.Expected(highest + 50_000, now) - line.Expected(highest, now), 0, 3 * 3600);
    }

    [Fact]
    public void The_line_passes_a_number_once_in_every_lap()
    {
        IReadOnlyList<double> passes = new PayoutLine(Line, long.MaxValue).Passes(600_000);
        IReadOnlyList<double> days = [.. passes.Zip(passes.Skip(1), (a, b) => (b - a) / 86_400)];
        Assert.Equal(passes.Order(), passes);
        Assert.All(days, d => Assert.InRange(d, 3, 14));
    }

    [Fact]
    public void Without_a_reading_there_is_no_answer() =>
        Assert.Throws<ArgumentException>(() => new PayoutLine(Line, Line[0].Time - 1));

    private static Pick Choose(IReadOnlyList<LineReading> line, string day)
    {
        List<ExitEntry> group = [.. Exits.Where(e => e.Day == day)];
        return new PayoutLine(line, group[0].Asked).Choose([.. group.Select(e => (e.Validator, e.Unlock))]);
    }
}
