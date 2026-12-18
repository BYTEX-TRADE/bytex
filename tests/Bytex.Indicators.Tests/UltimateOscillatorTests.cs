using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Buying pressure = close - min(low, previous close); true range = max(high, previous close) - that same floor.
// Each horizon averages pressure over range as a ratio of sums, and the oscillator is
// 100 * (4 * short + 2 * medium + long) / 7.
public class UltimateOscillatorTests
{
    [Fact]
    public void Values_match_a_hand_computed_table()
    {
        // Periods 1/2/3, so the table stays readable; the weights are still 4-2-1.
        // The seed bar only supplies the previous close.
        // H     L     C     prev  pressure  range  short    medium   long     value
        // 10    10    10    seed  -         -      -        -        -        -
        // 12    9     11    10    2         3      2/3      -        -        -
        // 11    10    10    11    0         1      0        2/4      -        -
        // 13    10    12    10    2         3      2/3      2/4      4/7      100 * (8/3 + 1 + 4/7) / 7 = 8900/147
        // 9     8     8.5   12    0.5       4      1/8      2.5/7    2.5/8    100 * (1/2 + 5/7 + 5/16) / 7 = 4275/196
        // 15    14    14.5  8.5   6         6.5    12/13    6.5/10.5 8.5/13.5 100 * (48/13 + 26/21 + 17/27) / 7 = 1366100/17199
        // The last two bars gap through the previous close, which is where the floor and ceiling earn their keep:
        // a plain high-minus-low range would miss the gap in both directions.
        UltimateOscillator ultosc = new(1, 2, 3);
        ultosc.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        Assert.True(ultosc.HasInputs);
        Assert.False(ultosc.IsInitialized);

        (decimal High, decimal Low, decimal Close, decimal? Value)[] rows =
        [
            (12m, 9m, 11m, null),
            (11m, 10m, 10m, null),
            (13m, 10m, 12m, 8900m / 147m),
            (9m, 8m, 8.5m, 4275m / 196m),
            (15m, 14m, 14.5m, 1366100m / 17199m),
        ];

        foreach ((decimal high, decimal low, decimal close, decimal? value) in rows)
        {
            ultosc.Update(Make.Bar(high, low, close));
            if (value is null)
            {
                Assert.False(ultosc.IsInitialized);
            }
            else
            {
                Assert.True(ultosc.IsInitialized);
                Check.Close(value.Value, ultosc.Value, because: "ultimate oscillator");
            }
        }
    }

    [Fact]
    public void It_waits_for_the_longest_horizon_plus_the_seed_bar()
    {
        UltimateOscillator ultosc = new();
        for (int i = 0; i < UltimateOscillator.DefaultLongPeriod; i++)
        {
            ultosc.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
            Assert.False(ultosc.IsInitialized);
        }

        ultosc.Update(Make.Bar(high: 11m, low: 9m, close: 10m));
        Assert.True(ultosc.IsInitialized);
        // Every bar closes mid-range, so pressure is half of range on every horizon.
        Check.Close(50m, ultosc.Value);
    }

    [Fact]
    public void A_flat_series_reads_as_the_middle()
    {
        UltimateOscillator ultosc = new(1, 2, 3);
        for (int i = 0; i < 6; i++)
        {
            ultosc.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        }

        Assert.True(ultosc.IsInitialized);
        Assert.Equal(50m, ultosc.Value);
    }

    [Fact]
    public void Closing_at_the_top_of_every_range_reads_as_one_hundred()
    {
        UltimateOscillator ultosc = new(1, 2, 3);
        ultosc.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        for (int i = 0; i < 3; i++)
        {
            // Each close is the high, so pressure is the whole of true range on every horizon.
            ultosc.Update(Make.Bar(high: 12m, low: 10m, close: 12m));
            ultosc.Update(Make.Bar(high: 12m, low: 10m, close: 12m));
        }

        Assert.True(ultosc.IsInitialized);
        Assert.Equal(100m, ultosc.Value);
    }

    [Fact]
    public void It_refuses_inputs_without_a_range()
    {
        UltimateOscillator ultosc = new();
        Assert.Throws<NotSupportedException>(() => ultosc.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => ultosc.Update(Make.Quote(bid: 9m, ask: 11m)));
        Assert.Throws<NotSupportedException>(() => ultosc.Update(Make.Trade(price: 10m)));
    }

    [Theory]
    [InlineData(0, 14, 28, "shortPeriod")]
    [InlineData(7, 0, 28, "mediumPeriod")]
    [InlineData(7, 14, 0, "longPeriod")]
    public void A_period_below_one_is_rejected_under_its_own_name(int shortPeriod, int mediumPeriod, int longPeriod, string parameter)
    {
        Assert.Equal(parameter, Assert.Throws<ArgumentOutOfRangeException>(() => new UltimateOscillator(shortPeriod, mediumPeriod, longPeriod)).ParamName);
    }

    [Fact]
    public void Reset_forgets_the_previous_close()
    {
        UltimateOscillator ultosc = new(1, 2, 3);
        ultosc.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        ultosc.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        ultosc.Update(Make.Bar(high: 11m, low: 10m, close: 10m));
        ultosc.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Check.Close(8900m / 147m, ultosc.Value);

        ultosc.Reset();

        Assert.False(ultosc.HasInputs);
        Assert.False(ultosc.IsInitialized);
        Assert.Equal(0m, ultosc.Value);

        // The same bars after a reset reproduce the same value, so no previous close survives.
        ultosc.Update(Make.Bar(high: 10m, low: 10m, close: 10m));
        ultosc.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        ultosc.Update(Make.Bar(high: 11m, low: 10m, close: 10m));
        ultosc.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Check.Close(8900m / 147m, ultosc.Value);
    }
}
