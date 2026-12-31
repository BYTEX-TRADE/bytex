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

    [Theory]
    [InlineData(60_000_000_000L)]
    [InlineData(-1L)]
    public void ImpossiblePrimaryTimeCannotPoisonTheNextDecision(long offset)
    {
        var bars = Experiment.Data("clean").ToList();
        var first = bars[1];
        bars.Insert(1, first with { EventTime = first.EventTime.AddNanos(offset) });
        var run = Experiment.Execute("clock", true, bars, 6);
        Assert.Equal(1, run.Strategy.RejectedTimestamps);
        Assert.Equal("enter", run.Strategy.Decisions[0].Action);
        Assert.Equal(6, run.Result.TotalOrders);
    }

    [Fact]
    public void InjectedObservationCannotRaiseTheLossThreshold()
    {
        var bars = Experiment.Data("spike").ToArray();
        var p = new Price(50050m, 2);
        bars[7] = bars[7] with { Open = p, High = p, Low = p, Close = p };
        var run = Experiment.Execute("spike", false, bars, 6);
        Assert.Equal(50050m, run.Result.Fills[2].LastPx.Value);
        Assert.Equal("wait", run.Strategy.Decisions[3].Action);
        Assert.Equal("exit", run.Strategy.Decisions[5].Action);
    }

    [Fact]
    public void AnotherImpulseCannotStackDelayedEntries()
    {
        var bars = Experiment.Data("clean").ToArray();
        bars[3] = bars[1] with { EventTime = bars[3].EventTime, CreatedTime = bars[3].CreatedTime };
        var latency = new Bytex.Backtest.LatencyModel(TimeSpan.Zero, TimeSpan.FromSeconds(75),
            TimeSpan.Zero, TimeSpan.Zero);
        var run = Experiment.Execute("delay", false, bars, 6, latency: latency);
        Assert.Equal("enter", run.Strategy.Decisions[0].Action);
        Assert.Equal("wait", run.Strategy.Decisions[1].Action);
        Assert.Single(run.Result.Fills, f => f.Side == Bytex.Core.Model.OrderSide.Buy);
    }

    [Fact]
    public void LateFillAfterReversalIsUnwoundOnNextPrimary()
    {
        var latency = new Bytex.Backtest.LatencyModel(TimeSpan.Zero, TimeSpan.FromSeconds(75),
            TimeSpan.Zero, TimeSpan.Zero);
        var run = Experiment.Execute("delay", true, Experiment.Data("exit-outage"), 6, latency: latency);
        Assert.Equal("exit", run.Strategy.Decisions[2].Action);
        Assert.Equal("wait", run.Strategy.Decisions[3].Action);
        Assert.Equal(2, run.Result.TotalOrders);
        Assert.Equal(2, run.Result.Fills.Count);
    }

    [Fact]
    public void LaterDataCannotChangePreviouslyRecordedDecisions()
    {
        var prefix = Experiment.Data("clean").Take(6).ToArray();
        var partial = Experiment.Execute("prefix", true, prefix, 3);
        var full = Experiment.Execute("clean", true, Experiment.Data("clean"), 6);
        Assert.Equal(partial.Strategy.Decisions, full.Strategy.Decisions.Take(3));
        Assert.Equal(partial.Result.Fills.Select(f => f.LastPx), full.Result.Fills.Take(3).Select(f => f.LastPx));
    }
}
