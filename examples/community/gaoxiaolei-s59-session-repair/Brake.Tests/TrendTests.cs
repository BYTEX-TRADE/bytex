using System.Text.Json;
using Xunit;

namespace SessionRepair;

public sealed class TrendTests
{
    private static readonly DateTime End = new(2025, 1, 4, 0, 0, 0, DateTimeKind.Utc);
    private static readonly Quarter Flat = new(101, 99, 100);
    private static readonly Pulses All = new(true, true, true);

    private static TrendState Tape(DateTime end, decimal last = 110, bool skip = false)
    {
        var s = new TrendState();
        for (int n = 287; n >= 0; n--)
        {
            if (skip && n == 60)
            {
                continue;
            }
            var bar = n switch
            {
                0 => new Quarter(last, 99, last),
                >= 96 => new Quarter(101, 90, 95),
                _ => Flat
            };
            Assert.Equal(default, s.Step(end.AddMinutes(-15 * n), bar));
        }
        return s;
    }

    [Fact]
    public void DelayedPulseSurvivesRestartAndDuplicate()
    {
        var original = Tape(End);
        var state = JsonSerializer.Deserialize<TrendState>(JsonSerializer.Serialize(original))!;
        Assert.Equal(default, state.Step(End, Flat));
        Assert.Equal(All, state.Step(End.AddMinutes(15), Flat));
        Assert.Equal(default, state.Step(End.AddMinutes(30), Flat));
        Assert.Equal(End.AddHours(48).AddMinutes(15), state.AlignUntil);
    }

    [Fact]
    public void OppositeNextCandlesCannotChooseTheSignal()
    {
        var t = End.AddMinutes(15);
        Assert.Equal(All, Tape(End).Step(t, new Quarter(130, 100, 130)));
        Assert.Equal(All, Tape(End).Step(t, new Quarter(110, 70, 70)));
    }

    [Fact]
    public void TouchIsNotABreakout()
    {
        Assert.Equal(new Pulses(false, true, false), Tape(End, 101).Pending);
    }

    [Fact]
    public void IncompleteFourHourHistoryStaysSilent()
    {
        Assert.Equal(default, Tape(End.AddHours(1)).Pending);
        Assert.Equal(default, Tape(End, skip: true).Pending);
    }

    [Fact]
    public void MissingExecutionBarCancelsThePulse()
    {
        var s = Tape(End);
        Assert.Equal(default, s.Step(End.AddMinutes(30), Flat));
        Assert.Single(s.Window);
    }

    [Fact]
    public void NoCarryAcrossAnnualBlocks()
    {
        Assert.Equal(default, Tape(new DateTime(2025, 12, 30, 23, 0, 0, DateTimeKind.Utc)).Pending);
    }

    [Fact]
    public void MisalignedClockIsRejected()
    {
        Assert.Throws<ArgumentException>(() => new TrendState().Step(End.AddMinutes(1), Flat));
    }
}
