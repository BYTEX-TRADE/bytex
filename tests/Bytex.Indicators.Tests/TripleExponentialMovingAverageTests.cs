using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA1 - 3 * EMA2 + EMA3. Each stage smooths the preceding stage using the engine's
// first-value-seeded EMA with the same period, so there is no undefined prefix and IsInitialized flips on the Nth input.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Step_response_matches_hand_computed_expectation()
    {
        // N = 3, alpha = 2 / (3 + 1) = 0.5.
        // After seven observations of 8, EMA1 = EMA2 = EMA3 = 8 and TEMA = 8.
        // On the eighth observation of 16:
        //   EMA1 = 0.5 * 16 + 0.5 * 8  = 12
        //   EMA2 = 0.5 * 12 + 0.5 * 8  = 10
        //   EMA3 = 0.5 * 10 + 0.5 * 8  = 9
        //   TEMA = 3 * 12 - 3 * 10 + 9 = 15
        TripleExponentialMovingAverage tema = new(3);
        for (int i = 0; i < 7; i++)
        {
            tema.UpdateRaw(8m);
            Assert.Equal(8m, tema.Value);
        }

        tema.UpdateRaw(16m);
        Assert.Equal(15m, tema.Value);
        Assert.True(tema.IsInitialized);
    }

    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5
        // x     2   4     8      16
        // EMA1  2   3     5.5    10.75
        // EMA2  2   2.5   4      7.375
        // EMA3  2   2.25  3.125  5.25
        // TEMA  2   3.75  7.625  15.375
        TripleExponentialMovingAverage tema = new(3);
        decimal[] inputs = [2m, 4m, 8m, 16m];
        decimal[] want = [2m, 3.75m, 7.625m, 15.375m];

        for (int i = 0; i < inputs.Length; i++)
        {
            tema.UpdateRaw(inputs[i]);
            Assert.Equal(want[i], tema.Value);
        }
    }

    [Fact]
    public void Period_one_reproduces_every_input_price()
    {
        TripleExponentialMovingAverage tema = new(1);
        decimal[] inputs = [100m, 102.5m, 97.25m, 115.75m, 115.75m, 88.125m];

        foreach (decimal price in inputs)
        {
            tema.UpdateRaw(price);
            Assert.Equal(price, tema.Value);
            Assert.True(tema.IsInitialized);
        }
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(20)]
    public void Values_match_the_naive_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal[] want = Reference.Tema(closes, period);
        TripleExponentialMovingAverage tema = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            tema.UpdateRaw(closes[i]);
            Check.Close(want[i], tema.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void It_tracks_a_steady_trend_more_closely_than_the_plain_EMA()
    {
        TripleExponentialMovingAverage tema = new(10);
        ExponentialMovingAverage ema = new(10);
        for (int i = 1; i <= 200; i++)
        {
            tema.UpdateRaw(i);
            ema.UpdateRaw(i);
        }

        Assert.True(Math.Abs(200m - tema.Value) < 0.000001m, $"TEMA lag {200m - tema.Value}");
        Check.Close(4.5m, 200m - ema.Value, 0.000001m);
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_input()
    {
        TripleExponentialMovingAverage tema = new(4);

        for (int i = 1; i <= 3; i++)
        {
            tema.UpdateRaw(i);
            Assert.True(tema.HasInputs);
            Assert.False(tema.IsInitialized, $"after {i} inputs");
        }

        tema.UpdateRaw(4m);
        Assert.True(tema.IsInitialized);
        Assert.Equal(4, tema.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TripleExponentialMovingAverage(period));
    }

    [Fact]
    public void Quote_updates_honor_configured_price_type()
    {
        TripleExponentialMovingAverage bid = new(1, PriceType.Bid);
        TripleExponentialMovingAverage ask = new(1, PriceType.Ask);
        TripleExponentialMovingAverage mid = new(1, PriceType.Mid);

        bid.Update(Make.Quote(bid: 99m, ask: 101m));
        ask.Update(Make.Quote(bid: 99m, ask: 101m));
        mid.Update(Make.Quote(bid: 99m, ask: 101m));

        Assert.Equal(99m, bid.Value);
        Assert.Equal(101m, ask.Value);
        Assert.Equal(100m, mid.Value);
    }

    [Fact]
    public void Reset_clears_all_three_inner_averages()
    {
        TripleExponentialMovingAverage tema = new(3);
        tema.UpdateRaw(900m);
        tema.UpdateRaw(100m);
        tema.UpdateRaw(500m);

        tema.Reset();

        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0, tema.Count);
        Assert.Equal(0m, tema.Value);

        // If any inner EMA retained state, the post-reset sequence would diverge from the hand-computed table.
        tema.UpdateRaw(2m);
        Assert.Equal(2m, tema.Value);
        tema.UpdateRaw(4m);
        Assert.Equal(3.75m, tema.Value);
        tema.UpdateRaw(8m);
        Assert.Equal(7.625m, tema.Value);
    }
}
