namespace Sireadell.ExpiryRelease.Tests;

public sealed class RuleTests
{
    private static double[]? On(Mode mode, DateOnly day)
    {
        History history = new(2);
        history.Add(day, [Market.Make(1, 1), Market.Make(1, 1)]);
        return new Rule(mode, 1).Decide(history);
    }

    [Theory]
    [InlineData(2021, 1, 29, true)]
    [InlineData(2021, 1, 22, false)]
    [InlineData(2021, 1, 28, false)]
    [InlineData(2021, 12, 31, true)]
    [InlineData(2024, 2, 23, true)]
    [InlineData(2026, 11, 27, true)]
    public void Expiry_is_the_last_friday_of_the_month(int year, int month, int day, bool expiry) =>
        Assert.Equal(expiry, Rule.IsExpiry(new DateOnly(year, month, day)));

    [Fact]
    public void Every_month_has_exactly_one()
    {
        DateOnly first = new(2021, 1, 1);
        DateOnly[] days = [.. Enumerable.Range(0, 2160).Select(first.AddDays).Where(d => d < new DateOnly(2026, 12, 1)).Where(Rule.IsExpiry)];
        Assert.Equal(71, days.Length);
        Assert.Equal(71, days.Select(d => (d.Year, d.Month)).Distinct().Count());
    }

    [Fact]
    public void Each_mode_holds_its_own_week()
    {
        DateOnly expiry = new(2021, 1, 29);
        Assert.Equal([0.5, 0.5], On(Mode.Rule, expiry)!);
        Assert.Equal([0, 0], On(Mode.Rule, expiry.AddDays(7))!);
        Assert.Equal([0.5, 0.5], On(Mode.Before, expiry.AddDays(-7))!);
        Assert.Equal([0, 0], On(Mode.Before, expiry)!);
        Assert.Equal([0.5, 0.5], On(Mode.Later, expiry.AddDays(7))!);
        Assert.Equal([0, 0], On(Mode.Later, expiry)!);
        Assert.Equal([0.5, 0.5], On(Mode.Everything, expiry.AddDays(14))!);
    }

    [Fact]
    public void Nothing_is_decided_on_other_days() =>
        Assert.All(Enumerable.Range(1, 6), i => Assert.Null(On(Mode.Rule, new DateOnly(2021, 1, 29).AddDays(i))));

    [Fact]
    public void The_three_weeks_never_overlap()
    {
        DateOnly first = new(2021, 1, 1);
        foreach (DateOnly friday in Enumerable.Range(0, 300).Select(w => first.AddDays(7 * w)))
        {
            Assert.InRange(new[] { Mode.Rule, Mode.Before, Mode.Later }.Count(m => On(m, friday)![0] > 0), 0, 1);
        }
    }
}
