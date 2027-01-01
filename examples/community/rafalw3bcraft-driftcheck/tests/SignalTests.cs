using Xunit;

namespace DriftCheck.Tests;

public sealed class SignalTests
{
    [Fact]
    public void EqualEndpointsRequireDifferentDecisions()
    {
        Window steady = new();
        Window spike = new();
        Window two = new();
        for (int i = 0; i < 24; i++)
        {
            Assert.Null(steady.Push(100m + i * 0.10m));
            Assert.Null(spike.Push(100m + i * 0.01m));
            Assert.Null(two.Push(100m + i * 0.01m + (i >= 12 ? 1.08m : 0m)));
        }

        Signal a = steady.Push(102.40m)!.Value;
        Signal b = spike.Push(102.40m)!.Value;
        Signal c = two.Push(102.40m)!.Value;
        Assert.Equal(0.024m, a.Net);
        Assert.Equal(a.Net, b.Net);
        Assert.Equal(a.Net, c.Net);
        Assert.Equal(1m, a.Upside);
        Assert.InRange(a.Largest, 0.0426m, 0.0427m);
        Assert.True(a.Enter(0.25m));
        Assert.False(b.Enter(0.25m));
        Assert.False(c.Enter(0.25m));
        Assert.True(b.Enter(1m));
        Assert.True(c.Enter(1m));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1)]
    public void FlatFallingAndTinyGainsDoNotQualify(int cents)
    {
        Window window = new();
        Signal? signal = null;
        for (int i = 0; i <= 24; i++)
        {
            signal = window.Push(100m + i * cents / 100m);
        }

        Assert.False(signal!.Value.Enter(0.25m));
    }

    [Fact]
    public void RollingWindowDropsOldShockAndResetRequiresNewHistory()
    {
        Window window = new();
        window.Push(50m);
        for (int i = 0; i < 24; i++)
        {
            window.Push(100m + i);
        }

        Assert.True(window.Push(124m)!.Value.Enter(0.25m));
        window.Clear();
        Assert.Null(window.Push(125m));
    }

    [Fact]
    public void EntryAndExitUseInclusiveBoundaries()
    {
        Signal edge = new(0.003m, 0.65m, 0.25m);
        Assert.True(edge.Enter(0.25m));
        Assert.False(edge.Enter(0.2499m));
        Assert.False((edge with { Upside = 0.6499m }).Enter(0.25m));
        Assert.False(edge.Exit(99.41m, 100m, 35));
        Assert.True(edge.Exit(99.40m, 100m, 35));
        Assert.True(edge.Exit(100m, 100m, 36));
        Assert.True((edge with { Upside = 0.45m }).Exit(100m, 100m, 1));
    }
}
