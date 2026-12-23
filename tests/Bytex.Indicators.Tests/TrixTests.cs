using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = 100 * (EMA3_t / EMA3_{t-1} - 1), EMA3 = EMA(EMA(EMA(x, N), N), N) with the engine's first-value EMA seed.
// The third EMA's first value is only the seed for the next one, so the first valid observation is the bar on which
// the third EMA has seen N inputs and a previous third-stage value other than zero exists.
public class TrixTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // N = 3, alpha = 0.5. Seven closes of 8 leave all three EMAs at 8; the close of 16 then lifts
        // EMA1 to 12, EMA2 to 10 and EMA3 to 9, so TRIX = 100 * (9 / 8 - 1) = 12.5.
        Trix trix = new(3);
        decimal[] inputs = [8m, 8m, 8m, 8m, 8m, 8m, 8m, 16m];

        trix.UpdateRaw(inputs[0]);
        trix.UpdateRaw(inputs[1]);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        for (int i = 2; i < 7; i++)
        {
            trix.UpdateRaw(inputs[i]); // flat: the third EMA is at 8 and its previous value was 8
            Assert.True(trix.IsInitialized);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(inputs[7]);
        Check.Close(12.5m, trix.Value, because: "8th close");
    }

    [Fact]
    public void The_first_valid_observation_is_the_bar_the_third_EMA_has_seen_its_period()
    {
        Trix trix = new(3);

        trix.UpdateRaw(1m);
        Assert.False(trix.IsInitialized);
        trix.UpdateRaw(2m);
        Assert.False(trix.IsInitialized);
        trix.UpdateRaw(3m);

        // N = 3, alpha = 0.5: the three EMAs end at 2.25, 1.75 and 1.4375 against a previous third-stage value of
        // 1.125, so TRIX = 100 * (1.4375 / 1.125 - 1) = 27.77... %.
        Assert.True(trix.IsInitialized);
        Check.Close(250m / 9m, trix.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(20)]
    public void Values_match_the_naive_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.Trix(closes, period);
        Trix trix = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, trix.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, trix.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void A_zero_previous_third_EMA_does_not_initialize_the_indicator()
    {
        // (x - 0) / 0 is undefined; the engine must neither throw nor pretend to have a value.
        Trix trix = new(2);

        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(10m); // third EMA leaves zero, but its previous value was zero

        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(10m); // previous third-stage value is now 80/27, the new one 160/27: exactly +100 %
        Assert.True(trix.IsInitialized);
        Check.Close(100m, trix.Value);
    }

    [Fact]
    public void A_constant_series_gives_zero()
    {
        Trix trix = new(4);
        for (int i = 0; i < 12; i++)
        {
            trix.UpdateRaw(19.99m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void A_negative_period_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(-1));
    }

    [Fact]
    public void A_period_of_zero_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(0));
    }

    [Fact]
    public void Trades_contribute_their_price()
    {
        Trix trix = new(1);

        trix.Update(Make.Trade(price: 100m));
        trix.Update(Make.Trade(price: 200m));

        Assert.True(trix.IsInitialized);
        Assert.Equal(100m, trix.Value);
    }

    [Fact]
    public void Reset_forgets_the_smoothing()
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

        trix.UpdateRaw(8m);
        trix.UpdateRaw(8m);
        Assert.False(trix.IsInitialized);
        trix.UpdateRaw(8m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }
}
