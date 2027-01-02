using System.Text.Json;
using Xunit;

namespace SessionRepair;

public sealed class StructureTests
{
    private static readonly DateTime Day = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static RecoveryState Recover(int minute = 33, decimal recentLow = 99.9m)
    {
        RecoveryState state = new();
        for (int m = 1; m <= minute; m++)
        {
            decimal low = m == minute - 32 ? 99 : m == minute - 17 ? recentLow : 100;
            var result = state.Step(Day.AddMinutes(m), 100, low, m >= minute - 2 ? 101 : 100, m == minute);
            Assert.Equal(m == minute && recentLow > 99, result.RisingEntry);
        }
        return state;
    }

    [Fact]
    public void TieIsNotRising()
    {
        var s = Recover(recentLow: 99);
        Assert.False(s.Rising);
        s.Step(Day.AddMinutes(34), 100, 99.5m, 99.6m, false);
        for (int i = 35; i <= 36; i++)
        {
            s.Step(Day.AddMinutes(i), 100, 100, 101, false);
        }
        Assert.Equal((false, true, false), s.Step(Day.AddMinutes(37), 100, 100, 101, false));
    }

    [Theory]
    [InlineData(60, true)]
    [InlineData(61, false)]
    public void FailureDeadline(int wait, bool allowed)
    {
        var s = Recover();
        for (int i = 1; i < wait; i++)
        {
            s.Step(Day.AddMinutes(33 + i), 100, 100, 100, false);
        }
        s.Step(Day.AddMinutes(33 + wait), 100, 99.8m, 99.9m, false);
        Assert.Equal(allowed, s.Failure > 0);
    }

    [Theory]
    [InlineData(60, true)]
    [InlineData(61, false)]
    public void RetestDeadlineAndClockCutoff(int wait, bool allowed)
    {
        var s = Recover(959);
        s.Step(Day.AddMinutes(960), 100, 99.5m, 99.7m, false);
        for (int i = 1; i <= wait; i++)
        {
            var pulse = s.Step(Day.AddMinutes(960 + i), 100, 100, i > wait - 3 ? 101 : 100, false);
            Assert.Equal(allowed && i == wait, pulse.Candidate);
        }
    }

    [Fact]
    public void SnapshotAndDuplicateDoNotAddAConfirmation()
    {
        var s = Recover();
        s.Step(Day.AddMinutes(34), 100, 99.5m, 99.7m, false);
        s.Step(Day.AddMinutes(35), 100, 100, 101, false);
        var restored = JsonSerializer.SerializeToElement(s).Deserialize<RecoveryState>()!;
        Assert.False(restored.Step(Day.AddMinutes(35), 100, 100, 101, false).Second);
        Assert.False(restored.Step(Day.AddMinutes(36), 100, 100, 101, false).Second);
        Assert.True(restored.Step(Day.AddMinutes(37), 100, 100, 101, false).Candidate);
        Assert.False(restored.Step(Day.AddMinutes(38), 100, 100, 101, false).Candidate);
    }

    [Fact]
    public void EqualFloorBlocksCandidateAndConsumesSecondSignal()
    {
        var s = Recover();
        s.Step(Day.AddMinutes(34), 100, 99, 99.6m, false);
        for (int i = 35; i < 42; i++)
        {
            var pulse = s.Step(Day.AddMinutes(i), 100, 100, 101, false);
            Assert.Equal(i == 37, pulse.Second);
            Assert.False(pulse.Candidate);
        }
    }

    [Fact]
    public void GapDisablesUntilNewUtcDay()
    {
        var s = Recover();
        s.Step(Day.AddMinutes(35), 100, 99, 99.5m, false);
        Assert.True(s.Done);
        s.Step(Day.AddDays(1), 100, 99, 99.5m, false);
        Assert.True(s.Done);
        s.Step(Day.AddDays(1).AddMinutes(1), 102, 101, 102, false);
        Assert.False(s.Done);
        Assert.Equal(102, s.Open);
        Assert.Equal(0, s.First);
    }
}
