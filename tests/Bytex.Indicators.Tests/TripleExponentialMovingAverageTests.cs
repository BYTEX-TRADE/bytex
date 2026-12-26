// Draft tests/Bytex.Indicators.Tests/TripleExponentialMovingAverageTests.cs
// Hand-computed, period 3, alpha 0.5, first-value seed (engine EMA convention):
// x     2    4     8      16
// EMA1  2    3     5.5    10.75
// EMA2  2    2.5   4      7.375
// EMA3  2    2.25  3.125  5.25
// TEMA  2    3.75  7.625  15.375   (= 3*EMA1 - 3*EMA2 + EMA3, Decimal-verified independently)
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        TripleExponentialMovingAverage tema = new(3);
        decimal[] want = [2m, 3.75m, 7.625m, 15.375m];
        decimal[] inputs = [2m, 4m, 8m, 16m];
        for (int i = 0; i < inputs.Length; i++)
        {
            tema.UpdateRaw(inputs[i]);
            Assert.Equal(want[i], tema.Value);
        }
    }

    [Fact]
    public void Constant_series_stays_constant_and_initializes_on_Nth_input()
    {
        TripleExponentialMovingAverage tema = new(4);
        for (int i = 1; i <= 3; i++) { tema.UpdateRaw(10m); Assert.False(tema.IsInitialized); }
        tema.UpdateRaw(10m);
        Assert.True(tema.IsInitialized);
        Assert.Equal(10m, tema.Value);
        Assert.Equal(4, tema.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Period_must_be_positive(int period)
        => Assert.Throws<ArgumentOutOfRangeException>(() => new TripleExponentialMovingAverage(period));

    [Fact]
    public void Starter_issue_case_seven_eights_then_sixteen_gives_fifteen()
    {
        // Period 3: after seven 8s every EMA stage is 8; feeding 16 gives EMA stages 12, 10, 9.
        TripleExponentialMovingAverage tema = new(3);
        for (int i = 0; i < 7; i++) tema.UpdateRaw(8m);
        tema.UpdateRaw(16m);
        Assert.Equal(15m, tema.Value); // 3*12 - 3*10 + 9
    }

    [Fact]
    public void Period_one_reproduces_each_input()
    {
        TripleExponentialMovingAverage tema = new(1);
        foreach (decimal x in new[] { 2m, 4m, 8m, 16m, 3m })
        {
            tema.UpdateRaw(x);
            Assert.Equal(x, tema.Value);
            Assert.True(tema.IsInitialized);
        }
    }
}
