using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Xunit;

namespace Bytex.Indicators.Tests;

public sealed class VortexIndicatorTests
{
    private static readonly CandleSeries Series = CandleSeries.Parse("bx-candle:v2/BINANCE/BTC-USDT/minute/1/last/computed");

    private static Bar MakeBar(decimal high, decimal low, decimal close, long index)
    {
        decimal open = (high + low) / 2m;
        return new Bar(
            Series,
            Price.FromDecimal(open),
            Price.FromDecimal(high),
            Price.FromDecimal(low),
            Price.FromDecimal(close),
            Quantity.FromDecimal(1m),
            new UnixNanos(index * 60_000_000_000L),
            new UnixNanos(index * 60_000_000_000L));
    }

    [Fact]
    public void Matches_independently_computed_reference_values()
    {
        // Period = 3. Bar 0 seeds prevHigh=10, prevLow=8, prevClose=9.
        // Bar 1 (H=12, L=9, C=11): +VM=|12-8|=4, -VM=|9-10|=1, TR=max(3,|12-9|=3,|9-9|=0)=3
        // Bar 2 (H=14, L=11, C=13): +VM=|14-9|=5, -VM=|11-12|=1, TR=max(3,|14-11|=3,|11-11|=0)=3
        // Bar 3 (H=15, L=12, C=14): +VM=|15-11|=4, -VM=|12-14|=2, TR=max(3,|15-13|=2,|12-13|=1)=3
        // Over bars 1..3: sum(+VM)=13, sum(-VM)=4, sum(TR)=9 => VI+ = 13/9, VI- = 4/9.
        var vi = new VortexIndicator(3);

        vi.Update(MakeBar(10m, 8m, 9m, 1));
        Assert.False(vi.IsInitialized);

        vi.Update(MakeBar(12m, 9m, 11m, 2));
        Assert.False(vi.IsInitialized);

        vi.Update(MakeBar(14m, 11m, 13m, 3));
        Assert.False(vi.IsInitialized);

        vi.Update(MakeBar(15m, 12m, 14m, 4));
        Assert.True(vi.IsInitialized);
        Assert.Equal(13m / 9m, vi.Positive);
        Assert.Equal(4m / 9m, vi.Negative);

        // Bar 4 (H=13, L=10, C=11): +VM=|13-12|=1, -VM=|10-15|=5, TR=max(3,|13-14|=1,|10-14|=4)=4
        // Rolling window bars 2..4: sum(+VM)=5+4+1=10, sum(-VM)=1+2+5=8, sum(TR)=3+3+4=10 => VI+ = 1.0, VI- = 0.8.
        vi.Update(MakeBar(13m, 10m, 11m, 5));
        Assert.Equal(1.0m, vi.Positive);
        Assert.Equal(0.8m, vi.Negative);
    }

    [Fact]
    public void Flat_bars_with_zero_true_range_do_not_divide_by_zero()
    {
        var vi = new VortexIndicator(2);
        vi.Update(MakeBar(100m, 100m, 100m, 1));
        vi.Update(MakeBar(100m, 100m, 100m, 2));
        vi.Update(MakeBar(100m, 100m, 100m, 3));

        Assert.True(vi.IsInitialized);
        Assert.Equal(0m, vi.Positive);
        Assert.Equal(0m, vi.Negative);
    }

    [Fact]
    public void Reset_clears_state_and_matches_fresh_instance()
    {
        var vi = new VortexIndicator(2);
        vi.Update(MakeBar(10m, 8m, 9m, 1));
        vi.Update(MakeBar(12m, 9m, 11m, 2));
        vi.Update(MakeBar(14m, 11m, 13m, 3));
        Assert.True(vi.IsInitialized);

        vi.Reset();
        Assert.False(vi.HasInputs);
        Assert.False(vi.IsInitialized);
        Assert.Equal(0m, vi.Positive);
        Assert.Equal(0m, vi.Negative);

        vi.Update(MakeBar(10m, 8m, 9m, 1));
        vi.Update(MakeBar(12m, 9m, 11m, 2));
        vi.Update(MakeBar(14m, 11m, 13m, 3));
        Assert.True(vi.IsInitialized);
        Assert.Equal(9m / 6m, vi.Positive);
        Assert.Equal(2m / 6m, vi.Negative);
    }

    [Fact]
    public void Invalid_period_throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(-5));
    }

    [Fact]
    public void Factory_creates_vortex_indicator()
    {
        var factory = new BuiltinIndicatorFactory();
        var ind = factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "7" });
        var vi = Assert.IsType<VortexIndicator>(ind);
        Assert.Equal(7, vi.Period);
    }
}
