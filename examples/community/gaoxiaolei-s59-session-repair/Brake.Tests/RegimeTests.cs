using System.Text.Json;
using Xunit;

namespace SessionRepair;

public sealed class RegimeTests
{
    private static readonly DateTime Start = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static RegimeState History(int days = 31, int gap = -1, decimal first = 90m,
        decimal middle = 100m, decimal last = 110m)
    {
        var state = new RegimeState();
        for (int i = 1; i <= days * 96; i++)
        {
            if (i != gap)
            {
                var price = i == 96 ? first : i == days * 96 ? last : middle;
                state.Step(Start.AddMinutes(15 * i), price, false);
            }
        }
        return state;
    }

    [Fact]
    public void WarmUpAndMidnightUseTheLastCompletedDay()
    {
        var s = History(30);
        Assert.Equal(new Admission(true, false, false), s.Step(s.Last.AddMinutes(15), 200, true));
        Assert.Equal(new Admission(true, true, true), History().Step(Start.AddDays(31).AddMinutes(15), 1, true));
    }

    [Theory]
    [InlineData(110, 90, 110)]
    [InlineData(90, 110, 110)]
    [InlineData(120, 90, 110)]
    [InlineData(90, 120, 110)]
    public void BothTestsAreStrict(int first, int middle, int last)
    {
        var s = History(first: first, middle: middle, last: last);
        Assert.Equal(new Admission(true, true, false), s.Step(s.Last.AddMinutes(15), 1000, true));
    }

    [Fact]
    public void RestartKeepsTheSamePulseAndEntryPriceCannotChangeItsState()
    {
        var s = History();
        var copy = JsonSerializer.Deserialize<RegimeState>(JsonSerializer.Serialize(s))!;
        var end = s.Last.AddMinutes(15);
        Assert.True(copy.Step(end, 1000, true).Trend);
        Assert.True(s.Step(end, 1, true).Trend);
        Assert.Equal(default, s.Step(end, 1000, true));
    }

    [Fact]
    public void GapInvalidatesThatDayAndRestartsWarmUp()
    {
        var s = History(32, gap: 120);
        Assert.Equal(30, s.Closes.Count);
        Assert.False(s.Step(s.Last.AddMinutes(15), 120, true).Ready);
        Assert.Equal(31, History(33, gap: 120).Closes.Count);
    }

    [Fact]
    public void ATruncatedYearCannotOpenAcrossTheBoundary()
    {
        var s = new RegimeState();
        var t = new DateTime(2026, 11, 29, 0, 0, 0, DateTimeKind.Utc);
        s.Step(t, 100, false, 11);
        Assert.Equal(default, s.Step(t.AddMinutes(15), 101, true, 11));
    }

    [Fact]
    public void NoBorrowedHistoryFromThePreviousYear()
    {
        var s = History(366);
        Assert.False(s.Step(s.Last.AddMinutes(15), 110, true).Ready);
        Assert.Empty(s.Closes);
    }

    [Fact]
    public void ADayCannotStartInTheMiddle()
    {
        var s = new RegimeState();
        for (int i = 2; i <= 96; i++)
        {
            s.Step(Start.AddMinutes(15 * i), 101, false);
        }
        Assert.Empty(s.Closes);
        Assert.Throws<ArgumentException>(() => s.Step(s.Last.AddMinutes(1), 100, false));
    }

    [Fact]
    public void DecemberSeedIsReadOnceThenExpiresOnAGap()
    {
        var seed = "2024-01-01|" + string.Join("|", Enumerable.Range(80, 31));
        var s = new RegimeState();
        s.Step(Start.AddMinutes(15), 1, false, 12, seed);
        for (int i = 2; i <= 4; i++)
        {
            s.Step(Start.AddMinutes(i * 15), 1, false, 12, seed);
        }
        Assert.True(s.Step(Start.AddMinutes(75), 1, true, 12, seed).Trend);
        s.Step(Start.AddMinutes(105), 1, false, 12, seed);
        Assert.Empty(s.Closes);
    }

    [Fact]
    public void RejectMisdatedAndShortSeeds()
    {
        var wrong = "2025-01-01|" + string.Join("|", Enumerable.Range(80, 31));
        var t = Start.AddMinutes(15);
        Assert.Throws<ArgumentException>(() => new RegimeState().Step(t, 1, false, 12, wrong));
        Assert.Throws<ArgumentException>(() => new RegimeState().Step(t, 1, false, 12, "2024-01-01|98"));
    }
}
