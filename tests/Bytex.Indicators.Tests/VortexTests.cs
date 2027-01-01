using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class VortexTests
{
    [Fact]
    public void Factory_warms_up_on_two_transitions_then_evicts_the_oldest()
    {
        var v = Assert.IsType<Vortex>(new BuiltinIndicatorFactory().Create("VORTEX",
            new Dictionary<string, string> { ["period"] = "2" }));
        v.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(v.HasInputs);
        v.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(v.IsInitialized);
        v.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(v.IsInitialized);
        Assert.Equal(8m / 6m, v.Plus);
        Assert.Equal(3m / 6m, v.Minus);

        // Gap down: range 12 - 5 = 7, VM+ = 3 and VM- = 8.
        v.Update(7m, 5m, 6m);
        Assert.Equal(7m / 10m, v.Plus);
        Assert.Equal(10m / 10m, v.Minus);
        v.Reset();
        Assert.False(v.IsInitialized);
        Assert.False(v.HasInputs);
        Assert.Equal(0m, v.Plus);
        Assert.Equal(0m, v.Minus);
        v.UpdateRaw(1m);
        v.UpdateRaw(2m);
        v.UpdateRaw(2m);
        Assert.Equal(1m, v.Plus);
        Assert.Equal(1m, v.Minus);
    }

    [Fact]
    public void One_transition_can_go_flat_then_recover()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Vortex(0));
        var v = new Vortex(1);
        v.UpdateRaw(10m);
        v.UpdateRaw(10m);
        Assert.True(v.IsInitialized);
        Assert.Equal(0m, v.Plus);
        Assert.Equal(0m, v.Minus);
        v.Update(14m, 12m, 13m);
        Assert.Equal(1m, v.Plus);
        Assert.Equal(0.5m, v.Minus);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(14)]
    [InlineData(31)]
    public void Streaming_results_match_recomputing_each_window_from_scratch(int period)
    {
        var rng = new Random(431);
        var v = new Vortex(period);
        var bars = new List<(decimal High, decimal Low, decimal Close)>();
        for (int i = 0; i < 512; i++)
        {
            decimal low = rng.Next(90, 110) / 10m;
            decimal high = low + rng.Next(0, 8) / 10m;
            decimal close = (high + low) / 2m;
            bars.Add((high, low, close));
            v.Update(high, low, close);
            Assert.Equal(i >= period, v.IsInitialized);
            decimal plus = 0m, minus = 0m, range = 0m;
            for (int j = Math.Max(1, i - period + 1); j <= i; j++)
            {
                var a = bars[j - 1];
                var b = bars[j];
                plus += Math.Abs(b.High - a.Low);
                minus += Math.Abs(b.Low - a.High);
                range += Math.Max(b.High - b.Low,
                    Math.Max(Math.Abs(b.High - a.Close), Math.Abs(b.Low - a.Close)));
            }

            Assert.Equal(range == 0m ? 0m : plus / range, v.Plus);
            Assert.Equal(range == 0m ? 0m : minus / range, v.Minus);
        }
    }
}
