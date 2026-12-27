using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace TwinTape.Tests;

public sealed class BoundaryTests
{
    [Fact]
    public void RandomBudgetIsExactRepeatableAndWithoutReplacement()
    {
        long[] times = [1, 2, 3, 4, 5];
        foreach (int n in Enumerable.Range(0, 6))
        {
            var draw = Study.Sample(times, n, 42);
            Assert.Equal(n, draw.Count);
            Assert.True(draw.IsSubsetOf(times));
            Assert.True(draw.SetEquals(Study.Sample(times, n, 42)));
        }

        Assert.Equal([1L, 2, 3, 4, 5], times);
    }

    [Theory]
    [InlineData(999999999, true)]
    [InlineData(1000000000, true)]
    [InlineData(1000000001, false)]
    public void DeadlineUsesArrivalThenInsertion(int delay, bool accepted)
    {
        var bars = Experiment.Data("clean").ToArray();
        bars[0] = bars[0] with { CreatedTime = bars[0].EventTime.AddNanos(delay) };
        var run = Experiment.Execute("boundary", true, bars, 6);
        Assert.Equal(accepted ? "enter" : "block", run.Strategy.Decisions[0].Action);
        var reversed = Experiment.Execute("boundary", true, bars, 6, reverse: true);
        Assert.Equal(delay < 1000000000 ? "enter" : "block", reversed.Strategy.Decisions[0].Action);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void RevisionCannotOpenPosition(int index)
    {
        var bars = Experiment.Data("clean").ToArray();
        bars[index] = bars[index] with { IsRevision = true };
        var run = Experiment.Execute("revision", true, bars, 6);
        Assert.Equal("block", run.Strategy.Decisions[0].Action);
        Assert.Equal("enter", run.Strategy.Decisions[2].Action);
    }

    [Fact]
    public void MissingPrimaryForcesExitAtNextCallback()
    {
        var bars = Experiment.Data("exit-outage").Where((_, i) => i != 2);
        var run = Experiment.Execute("gap", true, bars, 5);
        Assert.Equal("primary-gap", run.Strategy.Decisions[1].Health);
        Assert.Equal("exit", run.Strategy.Decisions[1].Action);
        Assert.Equal(2, run.Result.Fills.Count);
    }

    [Theory]
    [InlineData(50500, 5)]
    [InlineData(49995, 1)]
    public void RiskExitsEvenOnFlatCandlesWithoutReference(int price, int elapsed)
    {
        var bars = Experiment.Data("exit-outage").ToArray();
        for (int i = 2; i < bars.Length; i++)
        {
            Price p = new(price, 2);
            bars[i] = bars[i] with { Open = p, High = p, Low = p, Close = p };
        }

        var run = Experiment.Execute("risk", true, bars, 6);
        Assert.Equal("exit", run.Strategy.Decisions[elapsed].Action);
        Assert.Equal(2, run.Result.Fills.Count);
    }
}
