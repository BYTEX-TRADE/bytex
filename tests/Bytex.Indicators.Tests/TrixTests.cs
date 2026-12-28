using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = (E3 - previous E3) / previous E3 * 100, where E3 is an EMA of an EMA of an EMA. Every EMA is seeded with its
// first input, so E3 has seen `period` inputs one step before the first value: period + 1 inputs are needed.
public class TrixTests
{
    [Fact]
    public void Values_match_the_worked_example_and_its_continuation()
    {
        // Period 3, so each EMA moves halfway to its input. After seven inputs of 8 every average is 8, then
        //   input 16: E1 = 12, E2 = 10,   E3 = 9     -> 9/8 - 1     = 12.5 %
        //   input 16: E1 = 14, E2 = 12,   E3 = 10.5  -> 10.5/9 - 1  = 50/3 %
        //   input 8:  E1 = 11, E2 = 11.5, E3 = 11    -> 11/10.5 - 1 = 100/21 %
        Trix trix = new(3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        trix.UpdateRaw(16m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);

        trix.UpdateRaw(16m);
        Check.Close(50m / 3m, trix.Value);

        trix.UpdateRaw(8m);
        Check.Close(100m / 21m, trix.Value);
    }

    [Fact]
    public void Values_match_a_hand_computed_table_without_a_flat_start()
    {
        // Period 3, inputs 2 4 8 4: E1 = 2, 3, 5.5, 4.75; E2 = 2, 2.5, 4, 4.375; E3 = 2, 2.25, 3.125, 3.75.
        Trix trix = new(3);
        foreach (decimal value in new[] { 2m, 4m, 8m })
        {
            trix.UpdateRaw(value);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(4m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(20m, trix.Value); // 3.75 / 3.125 - 1
    }

    /// <summary>
    /// The third average k inputs after a price that was flat at <paramref name="from"/> jumps to <paramref name="to"/>
    /// and stays there, without running an average. With alpha = 2 / (N + 1), r = 1 - alpha and D(k) the share of the
    /// jump still missing, D(k) = r * D(k - 1) + alpha * (input's D(k)). Solving that once per stage gives
    ///   stage 1: r^k
    ///   stage 2: r^k * (1 + k * alpha)
    ///   stage 3: r^k * (1 + k * alpha + k * (k + 1) / 2 * alpha^2)
    /// </summary>
    private static decimal ThirdAverageAfterJump(decimal from, decimal to, int period, int k)
    {
        decimal alpha = 2m / (period + 1m);
        decimal decay = 1m;
        for (int i = 0; i < k; i++)
        {
            decay *= 1m - alpha;
        }

        return to - (to - from) * decay * (1m + k * alpha + k * (k + 1) / 2m * alpha * alpha);
    }

    [Theory]
    [InlineData(1, 100, 130)]
    [InlineData(2, 100, 130)]
    [InlineData(3, 100, 130)]
    [InlineData(5, 100, 130)]
    [InlineData(15, 100, 130)]
    [InlineData(30, 100, 130)]
    [InlineData(1, 130, 100)]
    [InlineData(2, 130, 100)]
    [InlineData(3, 130, 100)]
    [InlineData(5, 130, 100)]
    [InlineData(15, 130, 100)]
    [InlineData(30, 130, 100)]
    public void A_price_jump_matches_the_closed_form(int period, int from, int to)
    {
        Trix trix = new(period);
        for (int i = 0; i < period; i++)
        {
            trix.UpdateRaw(from);
        }

        for (int k = 1; k <= 40; k++)
        {
            trix.UpdateRaw(to);

            decimal previous = ThirdAverageAfterJump(from, to, period, k - 1);
            decimal current = ThirdAverageAfterJump(from, to, period, k);
            Assert.True(trix.IsInitialized);
            Check.Close(100m * (current / previous - 1m), trix.Value, because: $"{k} inputs after the jump");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(15)]
    public void Values_match_the_naive_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal[] third = closes;
        for (int stage = 0; stage < 3; stage++)
        {
            third = Reference.EmaSeededWithFirstValue(third, period);
        }

        decimal?[] want = Reference.Roc(third, 1);
        Trix trix = new(period);
        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            Assert.Equal(i >= period, trix.IsInitialized);
            Check.Close(i >= period ? want[i]!.Value : 0m, trix.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void A_steady_one_percent_rise_settles_at_one()
    {
        // Once the seed has faded, every average of a series growing 1 % per input grows 1 % per input itself.
        // At period 5 the seed fades by 2/3 per input, so after 200 inputs less than 1e-30 of it is left.
        Trix trix = new(5);
        decimal price = 100m;
        for (int i = 0; i < 200; i++)
        {
            trix.UpdateRaw(price);
            price *= 1.01m;
        }

        Check.Close(1m, trix.Value);
    }

    [Fact]
    public void A_period_of_one_is_the_rate_of_change_over_one_input()
    {
        Trix trix = new(1);
        RateOfChange roc = new(1);
        foreach (decimal close in Series.Closes)
        {
            trix.UpdateRaw(close);
            roc.UpdateRaw(close);
            Assert.Equal(roc.IsInitialized, trix.IsInitialized);
            Assert.Equal(roc.Value, trix.Value);
        }
    }

    [Fact]
    public void A_constant_series_gives_exactly_zero_and_stays_initialized()
    {
        Trix trix = new(4);
        for (int i = 1; i <= 30; i++)
        {
            trix.UpdateRaw(19.99m);
            Assert.Equal(i >= 5, trix.IsInitialized);
            Assert.Equal(0m, trix.Value);
        }
    }

    [Fact]
    public void A_zero_previous_average_gives_no_value_and_the_next_input_recovers()
    {
        // (x - 0) / 0 is undefined; the engine must neither throw nor pretend to have a value.
        Trix trix = new(1);
        foreach (decimal value in new[] { 0m, 0m, 8m })
        {
            trix.UpdateRaw(value);
            Assert.False(trix.IsInitialized);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(12m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(50m, trix.Value);

        trix.UpdateRaw(0m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(-100m, trix.Value);

        trix.UpdateRaw(6m); // the previous average is zero again
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(9m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(50m, trix.Value);
    }

    [Fact]
    public void A_negative_previous_average_is_divided_by_as_it_is()
    {
        // The third average goes from -8 to -9: (-9 + 8) / -8 = +12.5 %.
        Trix trix = new(3);
        for (int i = 0; i < 4; i++)
        {
            trix.UpdateRaw(-8m);
        }

        trix.UpdateRaw(-16m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void A_change_too_large_for_a_decimal_gives_no_value_and_the_next_input_recovers()
    {
        // From 1e-28 to 1 is 1e30 %, and a decimal ends near 7.9e28.
        Trix trix = new(1);
        trix.UpdateRaw(0.0000000000000000000000000001m);

        trix.UpdateRaw(1m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(2m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(100m, trix.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(period));
    }

    [Fact]
    public void Bars_contribute_their_close()
    {
        Trix trix = new(1);

        trix.Update(Make.Bar(high: 300m, low: 100m, close: 200m));
        trix.Update(Make.Bar(high: 400m, low: 50m, close: 250m));

        Assert.Equal(25m, trix.Value);
    }

    [Fact]
    public void Trades_contribute_their_price()
    {
        Trix trix = new(1);

        trix.Update(Make.Trade(price: 200m));
        trix.Update(Make.Trade(price: 250m));

        Assert.Equal(25m, trix.Value);
    }

    [Theory]
    // bid 100 -> 110, ask 200 -> 250, mid 150 -> 180. A quote has no last price, so Last reads the mid.
    [InlineData(PriceType.Bid, 10)]
    [InlineData(PriceType.Ask, 25)]
    [InlineData(PriceType.Mid, 20)]
    [InlineData(PriceType.Last, 20)]
    public void Quotes_contribute_the_configured_side(PriceType priceType, int expected)
    {
        Trix trix = new(1, priceType);

        trix.Update(Make.Quote(bid: 100m, ask: 200m));
        trix.Update(Make.Quote(bid: 110m, ask: 250m));

        Assert.Equal(expected, trix.Value);
    }

    [Fact]
    public void Reset_forgets_all_three_averages()
    {
        Trix trix = new(3);
        List<(bool, decimal)> first = Run(trix);

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        Assert.Equal(first, Run(trix));
    }

    private static List<(bool, decimal)> Run(Trix trix)
    {
        List<(bool, decimal)> states = [];
        foreach (decimal close in Series.Closes)
        {
            trix.UpdateRaw(close);
            states.Add((trix.IsInitialized, trix.Value));
        }

        return states;
    }
}
