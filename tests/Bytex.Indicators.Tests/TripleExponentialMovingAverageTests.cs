using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TEMA (Mulloy, 1994): 3 * EMA1 - 3 * EMA2 + EMA3. Every stage follows the engine's EMA convention (first-value seed),
// so there is no undefined prefix; the engine raises IsInitialized once N inputs have been seen.
public class TripleExponentialMovingAverageTests
{
    [Fact]
    public void Values_match_a_hand_computed_step()
    {
        // N = 3, alpha = 0.5
        // x     8 (seven times)  16    16    16     16
        // EMA1  8                12    14    15     15.5
        // EMA2  8                10    12    13.5   14.5
        // EMA3  8                9     10.5  12     13.25
        // TEMA  8                15    16.5  16.5   16.25
        TripleExponentialMovingAverage tema = new(3);
        for (int i = 0; i < 7; i++)
        {
            tema.UpdateRaw(8m);
            Assert.Equal(8m, tema.Value);
        }

        foreach (decimal want in new[] { 15m, 16.5m, 16.5m, 16.25m })
        {
            tema.UpdateRaw(16m);
            Assert.Equal(want, tema.Value);
        }
    }

    [Theory]
    // The StockCharts closes through 3a - 3b + c in exact rational arithmetic (Python fractions), rounded once, to 24 places.
    [InlineData(5, 0, "44.338900000000000000000000")]
    [InlineData(5, 1, "44.163888888888888888888889")]
    [InlineData(5, 2, "44.132070370370370370370370")]
    [InlineData(5, 4, "44.094413991769547325102881")]
    [InlineData(5, 5, "44.610295747599451303155007")]
    [InlineData(5, 15, "46.111445933798302546667840")]
    [InlineData(5, 24, "45.936565037533229233314028")]
    [InlineData(14, 1, "44.252094488888888888888889")]
    [InlineData(14, 13, "46.221144156192740055102003")]
    [InlineData(14, 14, "46.360768974936933970922108")]
    [InlineData(14, 24, "46.138076129055571838545583")]
    public void Values_match_exact_fractions_on_a_published_series(int period, int index, string expected)
    {
        TripleExponentialMovingAverage tema = new(period);
        for (int i = 0; i <= index; i++)
        {
            tema.UpdateRaw(Series.StockChartsCloses[i]);
        }

        Check.Close(Series.Parse(expected)[0], tema.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(20)]
    public void Values_match_the_direct_weighted_sum_on_a_long_series(int period)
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
    public void A_period_of_one_is_the_input_itself()
    {
        TripleExponentialMovingAverage tema = new(1);

        foreach (decimal close in Series.Closes)
        {
            tema.UpdateRaw(close);
            Assert.Equal(close, tema.Value);
            Assert.True(tema.IsInitialized);
        }
    }

    [Fact]
    public void A_flat_market_stays_exact_when_alpha_does_not_terminate()
    {
        TripleExponentialMovingAverage tema = new(20); // alpha = 2 / 21

        for (int i = 0; i < 1_000; i++)
        {
            tema.UpdateRaw(45_012.37m);
            Assert.Equal(45_012.37m, tema.Value);
        }
    }

    [Fact]
    public void It_follows_an_accelerating_trend_that_DEMA_lags()
    {
        // The third stage cancels the lag on t^2. DEMA cancels it only on t, and keeps 2 * ((N - 1) / 2)^2 = 40.5 here.
        TripleExponentialMovingAverage tema = new(10);
        DoubleExponentialMovingAverage dema = new(10);
        for (int i = 1; i <= 400; i++)
        {
            tema.UpdateRaw(i * i);
            dema.UpdateRaw(i * i);
        }

        Check.Close(160_000m, tema.Value, 0.000001m);
        Check.Close(160_000m - 40.5m, dema.Value, 0.000001m);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Large_inputs_do_not_overflow_when_the_result_is_representable(int sign)
    {
        // decimal.MaxValue is about 7.9e28, so three times any of these is not a decimal, while each TEMA is.
        TripleExponentialMovingAverage tema = new(3);
        tema.UpdateRaw(sign * 4e28m);
        Assert.Equal(sign * 4e28m, tema.Value);
        tema.UpdateRaw(sign * 6e28m);
        Assert.Equal(sign * 5.75e28m, tema.Value);
        tema.UpdateRaw(sign * 4e28m);
        Assert.Equal(sign * 4.375e28m, tema.Value);

        // Here even three times the gap between the first two stages is out of range.
        tema.Reset();
        tema.UpdateRaw(sign * -7e28m);
        tema.UpdateRaw(sign * 7e28m);
        Assert.Equal(sign * 5.25e28m, tema.Value);
    }

    [Fact]
    public void An_input_whose_result_is_not_representable_changes_nothing()
    {
        TripleExponentialMovingAverage tema = new(3);
        TripleExponentialMovingAverage untouched = new(3);
        foreach (TripleExponentialMovingAverage each in new[] { tema, untouched })
        {
            each.UpdateRaw(-7.5e28m);
            each.UpdateRaw(7.5e28m);
            Assert.Equal(5.625e28m, each.Value);
        }

        Assert.Throws<OverflowException>(() => tema.UpdateRaw(7.5e28m)); // the exact result is 8.4375e28

        Assert.Equal(5.625e28m, tema.Value);
        Assert.Equal(2, tema.Count);
        Assert.False(tema.IsInitialized);

        // A stage that had moved would show up in the values that follow.
        foreach (decimal next in new[] { 1e28m, -2e28m, 3m })
        {
            tema.UpdateRaw(next);
            untouched.UpdateRaw(next);
            Assert.Equal(untouched.Value, tema.Value);
        }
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
    [InlineData(PriceType.Bid, 99)]
    [InlineData(PriceType.Ask, 101)]
    [InlineData(PriceType.Mid, 100)]
    [InlineData(PriceType.Last, 100)] // a quote has no last price, so the base class reads its mid
    public void It_reads_the_configured_side_of_a_quote(PriceType priceType, int expected)
    {
        TripleExponentialMovingAverage tema = new(5, priceType);

        tema.Update(Make.Quote(bid: 99m, ask: 101m));

        Assert.Equal(expected, tema.Value);
    }

    [Fact]
    public void Bars_feed_the_close_and_trades_feed_the_price()
    {
        TripleExponentialMovingAverage tema = new(3);

        tema.Update(Make.Bar(high: 9m, low: 1m, close: 8m, open: 2m));
        Assert.Equal(8m, tema.Value);

        tema.Update(Make.Trade(16m));
        Assert.Equal(15m, tema.Value);
    }

    [Fact]
    public void Reset_clears_all_three_stages()
    {
        TripleExponentialMovingAverage tema = new(3);
        tema.UpdateRaw(900m);
        tema.UpdateRaw(100m);

        tema.Reset();

        Assert.False(tema.HasInputs);
        Assert.False(tema.IsInitialized);
        Assert.Equal(0, tema.Count);
        Assert.Equal(0m, tema.Value);

        // If any stage had kept its state, the first value after a reset would not be the input itself.
        tema.UpdateRaw(8m);
        Assert.Equal(8m, tema.Value);
        tema.UpdateRaw(16m);
        Assert.Equal(15m, tema.Value);
    }
}
