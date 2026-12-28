using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Chaikin money flow, period 3. Expected values were computed independently with exact
// rational arithmetic (Python fractions), not from this implementation:
//
//   bar  high low close volume   multiplier  money-flow volume
//   1    12   10  11    100      0           0
//   2    13   11  13    200      +1          +200
//   3    12   9   9     300      -1          -300
//   4    10   10  10    500      0 (no range) 0
//   5    15   12  14    150      +1/3        +50
//   6    14   13  13    50       -1          -50
//
//   CMF after bar 3: (0 + 200 - 300) / 600        = -1/6
//   CMF after bar 4: (200 - 300 + 0) / 1000       = -1/10
//   CMF after bar 5: (-300 + 0 + 50) / 950        = -5/19
//   CMF after bar 6: (0 + 50 - 50) / 700          = 0
public class ChaikinMoneyFlowTests
{
    private static readonly (decimal High, decimal Low, decimal Close, decimal Volume)[] Bars =
    [
        (12m, 10m, 11m, 100m),
        (13m, 11m, 13m, 200m),
        (12m, 9m, 9m, 300m),
        (10m, 10m, 10m, 500m),
        (15m, 12m, 14m, 150m),
        (14m, 13m, 13m, 50m),
    ];

    [Fact]
    public void Values_match_the_exact_rational_reference()
    {
        ChaikinMoneyFlow cmf = new(period: 3);
        decimal[] expected = [-1m / 6m, -1m / 10m, -5m / 19m, 0m];

        for (int i = 0; i < Bars.Length; i++)
        {
            (decimal high, decimal low, decimal close, decimal volume) = Bars[i];
            cmf.Update(Make.Bar(high: high, low: low, close: close, volume: volume));

            if (i < 2)
            {
                Assert.False(cmf.IsInitialized);
                Assert.Equal(0m, cmf.Value);
            }
            else
            {
                Assert.True(cmf.IsInitialized);
                Assert.Equal(expected[i - 2], cmf.Value);
            }
        }
    }

    [Fact]
    public void A_close_at_the_high_reads_plus_one_and_at_the_low_minus_one()
    {
        ChaikinMoneyFlow cmf = new(period: 2);
        cmf.Update(Make.Bar(high: 10m, low: 8m, close: 10m, volume: 30m));
        cmf.Update(Make.Bar(high: 12m, low: 9m, close: 12m, volume: 70m));
        Assert.Equal(1m, cmf.Value);

        cmf.Update(Make.Bar(high: 12m, low: 9m, close: 9m, volume: 100m));
        Assert.Equal(-3m / 17m, cmf.Value); // (+70 - 100) / 170
    }

    [Fact]
    public void Zero_volume_window_reads_zero_not_a_division_by_zero()
    {
        ChaikinMoneyFlow cmf = new(period: 2);
        cmf.Update(Make.Bar(high: 10m, low: 8m, close: 10m, volume: 0m));
        cmf.Update(Make.Bar(high: 10m, low: 8m, close: 8m, volume: 0m));

        Assert.True(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Reset_clears_the_window()
    {
        ChaikinMoneyFlow cmf = new(period: 3);
        foreach ((decimal high, decimal low, decimal close, decimal volume) in Bars)
        {
            cmf.Update(Make.Bar(high: high, low: low, close: close, volume: volume));
        }

        cmf.Reset();

        Assert.False(cmf.HasInputs);
        Assert.False(cmf.IsInitialized);
        Assert.Equal(0m, cmf.Value);
    }

    [Fact]
    public void Period_must_be_positive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ChaikinMoneyFlow(period: 0));
    }

    [Fact]
    public void Factory_creates_it_by_name()
    {
        BuiltinIndicatorFactory factory = new();
        ChaikinMoneyFlow cmf = Assert.IsType<ChaikinMoneyFlow>(
            factory.Create("CMF", new Dictionary<string, string> { ["period"] = "3" }));
        Assert.Equal(3, cmf.Period);
        Assert.Equal("CMF(3)", cmf.Name);
    }
}
