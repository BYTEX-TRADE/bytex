using System.Text.Json;
using Xunit;

namespace SessionRepair;

public sealed class BrakeTests
{
    private static readonly DateOnly Day = new(2024, 12, 31);
    private static readonly Ledger Start = new(100000m, 100000m, 0, null);

    [Fact]
    public void PeakAndThresholds()
    {
        var high = Start.Close(2000m, Day);
        Assert.Equal(1m, high.Close(-509.99m, Day).Scale(Day));
        var half = high.Close(-510m, Day);
        Assert.Equal(.5m, half.Scale(Day));
        Assert.Equal(1m, half.Close(1m, Day).Scale(Day));
        Assert.Equal(0m, high.Close(-1020m, Day).Scale(Day.AddDays(90)));
    }

    [Fact]
    public void SkipTwoDatesAndRestore()
    {
        var loss = Start.Close(-1m, Day).Close(-1m, Day);
        Assert.Equal(1m, loss.Close(0m, Day).Close(-1m, Day).Scale(Day.AddDays(1)));
        var paused = loss.Close(-1m, Day);
        var saved = JsonSerializer.SerializeToElement(paused);
        var restored = Ledger.Restore(saved);
        Assert.Equal(0m, restored.Scale(Day.AddDays(1)));
        Assert.Equal(0m, restored.Scale(Day.AddDays(2)));
        Assert.Equal(1m, restored.Scale(Day.AddDays(3)));
        Assert.Equal(0, restored.Losses);
    }

    [Fact]
    public void RejectBadSnapshot()
    {
        Assert.Throws<JsonException>(() => Ledger.Restore(JsonSerializer.SerializeToElement(new { Peak = 10 })));
    }

    [Fact]
    public void FloorToLotsAndRespectMinimum()
    {
        var half = Start.Close(-500m, Day);
        Assert.Equal(.024999m, half.Size(Day, .049999m, .000001m, .000010m));
        Assert.Equal(0m, half.Size(Day, .000019m, .000001m, .000010m));
        Assert.Equal(0m, half.Close(-500m, Day).Size(Day, 10m, 1m, 1m));
    }
}
