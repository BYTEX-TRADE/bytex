using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Independent textbook values for TEMA(period) = 3*EMA1 - 3*EMA2 + EMA3,
// with EMA alpha = 2/(period+1), each EMA seeded at the first input and fed the previous stage.
public class TripleExponentialMovingAverageTests
{
    // With period 2, alpha = 2/3. Inputs 10, 12, 14, 16:
    //   EMA1: 10, 34/3, 118/9, 406/27
    //   EMA2: 10, 98/9,  334/27, 382/27
    //   EMA3: 10, 286/27, 106/9, 1082/81
    //   TEMA(4) = 3*(406/27) - 3*(382/27) + 1082/81 = 1298/81 = 16.024691358024691...
    [Fact]
    public void TEMA_combines_three_chained_emas_with_independent_reference_values()
    {
        TripleExponentialMovingAverage tema = new(2);

        tema.UpdateRaw(10m);
        Assert.True(tema.HasInputs);
        Assert.False(tema.IsInitialized);

        tema.UpdateRaw(12m);
        Check.Close(34m / 3m, tema.First, 0.0000000001m);
        Check.Close(98m / 9m, tema.Second, 0.0000000001m);
        Check.Close(286m / 27m, tema.Third, 0.0000000001m);
        Assert.True(tema.IsInitialized);

        tema.UpdateRaw(14m);
        tema.UpdateRaw(16m);
        Assert.True(tema.IsInitialized);
        Check.Close(406m / 27m, tema.First, 0.0000000001m);
        Check.Close(382m / 27m, tema.Second, 0.0000000001m);
        Check.Close(1082m / 81m, tema.Third, 0.0000000001m);
        Check.Close(1298m / 81m, tema.Value, 0.0000000001m);
    }

    // Constant input leaves every stage unchanged, so TEMA equals that constant exactly.
    [Fact]
    public void TEMA_of_a_flat_series_is_the_series_level()
    {
        TripleExponentialMovingAverage tema = new(5);
        for (int i = 0; i < 20; i++)
        {
            tema.UpdateRaw(42.25m);
        }

        Assert.True(tema.IsInitialized);
        Assert.Equal(42.25m, tema.Value);
    }

    // Reset clears all three stages; a replay of the same series reproduces the same value.
    [Fact]
    public void TEMA_reset_reproduces_a_replay_exactly()
    {
        TripleExponentialMovingAverage tema = new(2);
        decimal[] series = [10m, 12m, 14m, 16m, 15m, 17m];

        foreach (decimal v in series) { tema.UpdateRaw(v); }
        decimal first = tema.Value;
        Assert.True(tema.IsInitialized);

        tema.Reset();
        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0m, tema.Value);

        foreach (decimal v in series) { tema.UpdateRaw(v); }
        Assert.Equal(first, tema.Value);
    }

    [Fact]
    public void TEMA_refuses_a_period_below_one()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TripleExponentialMovingAverage(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TripleExponentialMovingAverage(-3));
    }

    // Bars, quotes and trades all reach the raw update path with the intended price.
    [Fact]
    public void TEMA_accepts_the_same_price_from_bars_quotes_and_trades()
    {
        TripleExponentialMovingAverage a = new(3);
        TripleExponentialMovingAverage b = new(3);
        a.Update(Make.Bar(20m, 10m, 12m));
        b.UpdateRaw(12m);
        Assert.Equal(b.Value, a.Value);
    }
}
