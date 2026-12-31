using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = 100 * (ema3[t] / ema3[t - 1] - 1), where ema1 smooths the price and each later EMA smooths the one before.
// Every EMA is the engine EMA: alpha = 2 / (period + 1), seeded with its first input.
public class TrixTests
{
    [Fact]
    public void The_starter_example_gives_twelve_point_five()
    {
        // Period 3, alpha 1/2. Seven closes of 8 leave all three EMAs at 8. The eighth close, 16, moves them to
        // ema1 = 12, ema2 = 10, ema3 = 9. The previous ema3 was 8, so TRIX = 100 * (9 / 8 - 1) = 12.5.
        Trix trix = new(3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        trix.UpdateRaw(16m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void A_hand_computed_period_two_series_matches_step_by_step()
    {
        // Period 2, alpha 2/3. Closes 3, 6, 6, 12.
        // t1: all EMAs 3.
        // t2: ema1 = 5, ema2 = 13/3, ema3 = 35/9.           TRIX = 100 * ((35/9) / 3 - 1) = 800/27
        // t3: ema1 = 17/3, ema2 = 47/9, ema3 = 43/9.        TRIX = 100 * ((43/9) / (35/9) - 1) = 160/7
        // t4: ema1 = 89/9, ema2 = 25/3, ema3 = 193/27.      TRIX = 100 * ((193/27) / (43/9) - 1) = 6400/129
        Trix trix = new(2);
        decimal[] closes = [3m, 6m, 6m, 12m];
        decimal[] expected = [0m, 800m / 27m, 160m / 7m, 6400m / 129m];

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            Check.Close(expected[i], trix.Value, because: $"input #{i + 1}");
        }

        Assert.True(trix.IsInitialized);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(15)]
    public void Values_match_an_independent_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal[] e1 = Reference.EmaSeededWithFirstValue(closes, period);
        decimal[] e2 = Reference.EmaSeededWithFirstValue(e1, period);
        decimal[] e3 = Reference.EmaSeededWithFirstValue(e2, period);
        Trix trix = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            Assert.Equal(i + 1 >= Math.Max(period, 2), trix.IsInitialized);
            if (i + 1 >= Math.Max(period, 2))
            {
                Check.Close(100m * (e3[i] / e3[i - 1] - 1m), trix.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void Period_one_is_the_one_period_rate_of_change()
    {
        // With period 1 every EMA is the price itself, so TRIX is the plain one-period percentage change.
        Trix trix = new(1);
        trix.UpdateRaw(50m);
        Assert.False(trix.IsInitialized);

        trix.UpdateRaw(75m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(50m, trix.Value);

        trix.UpdateRaw(75m);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(30m);
        Assert.Equal(-60m, trix.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public void The_first_value_arrives_once_every_stage_has_seen_the_period_and_a_previous_value_exists(int period)
    {
        Trix trix = new(period);
        int firstValid = Math.Max(period, 2);
        for (int i = 0; i < firstValid - 1; i++)
        {
            trix.UpdateRaw(10m + i);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized, $"after {i + 1} inputs");
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(20m);

        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void A_constant_series_gives_zero()
    {
        Trix trix = new(5);
        for (int i = 0; i < 20; i++)
        {
            trix.UpdateRaw(42.5m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void A_rising_series_is_positive_and_a_falling_series_is_negative()
    {
        Trix up = new(3);
        Trix down = new(3);
        for (int i = 0; i < 15; i++)
        {
            up.UpdateRaw(100m + i);
            down.UpdateRaw(100m - i);
        }

        Assert.True(up.Value > 0m);
        Assert.True(down.Value < 0m);
    }

    [Fact]
    public void A_zero_previous_triple_ema_does_not_initialize_the_indicator()
    {
        // Every input is zero, so the previous third-stage value is zero and the percentage change is undefined.
        Trix trix = new(2);
        for (int i = 0; i < 5; i++)
        {
            trix.UpdateRaw(0m);
            Assert.False(trix.IsInitialized);
            Assert.Equal(0m, trix.Value);
        }

        // Leaving zero makes the next change defined, measured from a non-zero previous value.
        trix.UpdateRaw(4m);
        trix.UpdateRaw(4m);
        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void Negative_prices_are_handled_by_the_same_formula()
    {
        // Period 1: from -4 to -2 is a change of 100 * (-2 / -4 - 1) = -50.
        Trix trix = new(1);
        trix.UpdateRaw(-4m);
        trix.UpdateRaw(-2m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(-50m, trix.Value);
    }

    [Fact]
    public void Bars_contribute_their_close_and_trades_their_price()
    {
        Trix fromBars = new(1);
        fromBars.Update(Make.Bar(high: 210m, low: 190m, close: 200m));
        fromBars.Update(Make.Bar(high: 260m, low: 240m, close: 250m));

        Trix fromTrades = new(1);
        fromTrades.Update(Make.Trade(price: 200m));
        fromTrades.Update(Make.Trade(price: 250m));

        Assert.Equal(25m, fromBars.Value);
        Assert.Equal(25m, fromTrades.Value);
    }

    [Fact]
    public void Quotes_use_the_configured_price_type()
    {
        Trix trix = new(1, PriceType.Bid);
        trix.Update(Make.Quote(bid: 100m, ask: 110m));
        trix.Update(Make.Quote(bid: 110m, ask: 130m));

        Assert.Equal(PriceType.Bid, trix.PriceType);
        Assert.Equal(10m, trix.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(period));
    }

    [Fact]
    public void The_default_period_is_fifteen()
    {
        Trix trix = new();

        Assert.Equal(15, trix.Period);
        Assert.Equal("TRIX(15)", trix.Name);
        Assert.False(trix.HasInputs);
    }

    [Fact]
    public void Reset_returns_the_indicator_to_its_initial_state_and_a_replay_matches()
    {
        decimal[] closes = Series.Closes;
        Trix trix = new(4);
        List<decimal> first = [];
        foreach (decimal c in closes)
        {
            trix.UpdateRaw(c);
            first.Add(trix.Value);
        }

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        List<decimal> second = [];
        foreach (decimal c in closes)
        {
            trix.UpdateRaw(c);
            second.Add(trix.Value);
        }

        Assert.Equal(first, second);
    }
}
