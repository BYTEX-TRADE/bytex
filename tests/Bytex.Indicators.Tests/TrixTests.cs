using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = 100 * (EMA3[t] / EMA3[t-1] - 1), where EMA1 smooths the price, EMA2 smooths EMA1 and EMA3 smooths EMA2.
// Every EMA uses the engine convention of seeding with its first input, so a triple EMA exists from the first input
// and the first TRIX value exists on the second. IsInitialized waits for input period + 1.
public class TrixTests
{
    // Independent reference: recomputes all three EMAs from scratch for every index and shares no code with the engine.
    private static decimal[] ReferenceTripleEma(IReadOnlyList<decimal> x, int period)
    {
        decimal alpha = 2m / (period + 1);
        decimal[] stage = x.ToArray();
        for (int s = 0; s < 3; s++)
        {
            decimal[] next = new decimal[stage.Length];
            for (int i = 0; i < stage.Length; i++)
            {
                next[i] = i == 0 ? stage[0] : alpha * stage[i] + (1m - alpha) * next[i - 1];
            }

            stage = next;
        }

        return stage;
    }

    [Fact]
    public void The_starter_issue_example_gives_12_point_5()
    {
        // Period 3, alpha = 1/2. Seven closes of 8 leave every stage at 8. The eighth close, 16, gives
        // EMA1 = 12, EMA2 = 10, EMA3 = 9, and the previous EMA3 was 8: 100 * (9 / 8 - 1) = 12.5.
        Trix trix = new(3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        Assert.Equal(8m, trix.TripleEma);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(16m);

        Assert.Equal(9m, trix.TripleEma);
        Assert.Equal(12.5m, trix.Value);
        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void A_hand_computed_table_for_period_two()
    {
        // Period 2, alpha = 2/3.
        // x      3        6         3          9
        // EMA1   3        5         11/3       65/9
        // EMA2   3        13/3      35/9       55/9
        // EMA3   3        35/9      35/9       145/27
        // TRIX   -        100*(35/27 - 1) = 800/27      0      100*((145/27)/(35/9) - 1) = 800/21
        Trix trix = new(2);
        decimal[] inputs = [3m, 6m, 3m, 9m];
        decimal[] want = [0m, 800m / 27m, 0m, 800m / 21m];

        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            Check.Close(want[i], trix.Value, because: $"input #{i + 1}");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(15)]
    public void Values_match_the_independent_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal[] triple = ReferenceTripleEma(closes, period);
        Trix trix = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            Check.Close(triple[i], trix.TripleEma, because: $"triple EMA at index {i}");
            if (i == 0)
            {
                Assert.False(trix.IsInitialized);
                Assert.Equal(0m, trix.Value);
                continue;
            }

            decimal want = (triple[i] - triple[i - 1]) / triple[i - 1] * 100m;
            Check.Close(want, trix.Value, because: $"index {i}");
            Assert.Equal(i + 1 >= period + 1, trix.IsInitialized);
        }
    }

    [Fact]
    public void Period_one_is_the_one_period_percentage_change_of_the_price()
    {
        // With period 1 every EMA has alpha 1 and reproduces its input, so TRIX is the plain percentage change.
        Trix trix = new(1);
        decimal[] inputs = [50m, 75m, 75m, 30m];
        decimal[] want = [0m, 50m, 0m, -60m];

        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            Assert.Equal(want[i], trix.Value);
            Assert.Equal(i >= 1, trix.IsInitialized);
        }
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_input_period_plus_one()
    {
        Trix trix = new(4);
        for (int i = 1; i <= 4; i++)
        {
            trix.UpdateRaw(100m + i);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized, $"after {i} inputs");
        }

        trix.UpdateRaw(110m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(5, trix.Count);
    }

    [Fact]
    public void A_constant_series_reads_zero()
    {
        Trix trix = new(5);
        for (int i = 0; i < 20; i++)
        {
            trix.UpdateRaw(42m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void A_zero_previous_triple_EMA_reports_zero_and_is_not_initialized()
    {
        Trix trix = new(3);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        // Leaving zero: the previous triple EMA is still zero, so the change is undefined.
        trix.UpdateRaw(10m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        // Now the previous triple EMA is non-zero again.
        trix.UpdateRaw(10m);
        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void Bars_feed_the_close()
    {
        Trix fromBars = new(3);
        Trix fromCloses = new(3);
        foreach (Ohlcv bar in Series.Bars)
        {
            fromBars.Update(Make.Bar(bar));
            fromCloses.UpdateRaw(bar.Close);
            Assert.Equal(fromCloses.Value, fromBars.Value);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(period));
    }

    [Fact]
    public void Reset_returns_every_stage_to_its_initial_state()
    {
        Trix trix = new(3);
        foreach (decimal v in new[] { 8m, 8m, 8m, 8m, 8m, 8m, 8m, 16m })
        {
            trix.UpdateRaw(v);
        }

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        Assert.Equal(0m, trix.TripleEma);
        Assert.Equal(0, trix.Count);

        // Replaying the starter example after the reset reproduces 12.5 only if all three stages were cleared.
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        trix.UpdateRaw(16m);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void The_factory_builds_it_and_passes_priceType_through()
    {
        BuiltinIndicatorFactory factory = new();
        IIndicator indicator = factory.Create("trix", new Dictionary<string, string> { ["period"] = "6", ["priceType"] = "mid" });

        Trix trix = Assert.IsType<Trix>(indicator);
        Assert.Equal(6, trix.Period);
        Assert.Equal(Bytex.Core.Model.PriceType.Mid, trix.PriceType);
        Assert.Contains("TRIX", factory.Names);
    }
}
