using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Independent reference checks for Williams %R:
// %R = -100 * (HighestHigh(N) - Close) / (HighestHigh(N) - LowestLow(N)), in [-100, 0].
public class WilliamsPercentRTests
{
    [Fact]
    public void Williams_percent_r_matches_hand_computed_reference_values()
    {
        WilliamsPercentR willr = new(4);

        // Bar 1: H=110, L=100, C=105 -> not full yet
        willr.Update(Make.Bar(110m, 100m, 105m));
        Assert.True(willr.HasInputs);
        Assert.False(willr.IsInitialized);

        // Bar 2: H=115, L=102, C=112
        willr.Update(Make.Bar(115m, 102m, 112m));
        Assert.False(willr.IsInitialized);

        // Bar 3: H=120, L=108, C=110
        willr.Update(Make.Bar(120m, 108m, 110m));
        Assert.False(willr.IsInitialized);

        // Bar 4: H=118, L=104, C=106 -> window H=[110,115,120,118] max=120, L=[100,102,108,104] min=100
        // %R = -100 * (120 - 106) / (120 - 100) = -100 * 14 / 20 = -70
        willr.Update(Make.Bar(118m, 104m, 106m));
        Assert.True(willr.IsInitialized);
        Check.Close(-70m, willr.Value);

        // Bar 5: H=122, L=110, C=122 -> window H=[115,120,118,122] max=122, L=[102,108,104,110] min=102
        // Close equals highest high -> %R = 0
        willr.Update(Make.Bar(122m, 110m, 122m));
        Check.Close(0m, willr.Value);

        // Bar 6: H=116, L=98, C=98 -> window H=[120,118,122,116] max=122, L=[108,104,110,98] min=98
        // Close equals lowest low -> %R = -100
        willr.Update(Make.Bar(116m, 98m, 98m));
        Check.Close(-100m, willr.Value);

        // Bar 7: H=114, L=101, C=107 -> window H=[118,122,116,114] max=122, L=[104,110,98,101] min=98
        // %R = -100 * (122 - 107) / (122 - 98) = -100 * 15 / 24 = -62.5
        willr.Update(Make.Bar(114m, 101m, 107m));
        Check.Close(-62.5m, willr.Value);
    }

    [Fact]
    public void Flat_range_returns_neutral_midpoint_without_dividing_by_zero()
    {
        WilliamsPercentR willr = new(3);
        for (int i = 0; i < 3; i++)
        {
            willr.Update(Make.Bar(50m, 50m, 50m));
        }

        Assert.True(willr.IsInitialized);
        Assert.Equal(-50m, willr.Value);
    }

    [Fact]
    public void Period_of_one_initializes_on_the_first_bar()
    {
        WilliamsPercentR willr = new(1);
        // %R = -100 * (100 - 75) / (100 - 50) = -50
        willr.Update(Make.Bar(100m, 50m, 75m));
        Assert.True(willr.IsInitialized);
        Check.Close(-50m, willr.Value);
    }

    [Fact]
    public void Non_positive_period_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WilliamsPercentR(-5));
    }

    [Fact]
    public void Reset_clears_window_and_reproduces_identical_output_on_replay()
    {
        WilliamsPercentR willr = new(3);
        (decimal h, decimal l, decimal c)[] bars =
        [
            (105m, 95m, 100m),
            (110m, 98m, 108m),
            (112m, 101m, 103m),
        ];

        foreach ((decimal h, decimal l, decimal c) in bars)
        {
            willr.Update(h, l, c);
        }

        decimal firstRun = willr.Value;
        Assert.True(willr.IsInitialized);

        willr.Reset();
        Assert.False(willr.HasInputs);
        Assert.False(willr.IsInitialized);
        Assert.Equal(0m, willr.Value);

        foreach ((decimal h, decimal l, decimal c) in bars)
        {
            willr.Update(h, l, c);
        }

        Assert.Equal(firstRun, willr.Value);
    }

    [Fact]
    public void Factory_creates_Williams_percent_r_with_default_and_custom_period()
    {
        BuiltinIndicatorFactory factory = new();

        IIndicator def = factory.Create("WILLR", new Dictionary<string, string>());
        Assert.IsType<WilliamsPercentR>(def);
        Assert.Equal("WILLR(14)", def.Name);

        IIndicator custom = factory.Create("WILLR", new Dictionary<string, string> { ["period"] = "21" });
        WilliamsPercentR typed = Assert.IsType<WilliamsPercentR>(custom);
        Assert.Equal(21, typed.Period);
        Assert.Equal("WILLR(21)", typed.Name);
    }

    [Fact]
    public void Starter_example_gives_minus_seventy_five_on_the_first_complete_bar()
    {
        // The example from the Williams %R starter issue, period 3:
        // (10, 8, 9), (12, 9, 10), (11, 8, 9). Highest high 12, lowest low 8, close 9.
        // %R = -100 * (12 - 9) / (12 - 8) = -75.
        WilliamsPercentR willr = new(3);
        willr.Update(Make.Bar(10m, 8m, 9m));
        willr.Update(Make.Bar(12m, 9m, 10m));
        Assert.False(willr.IsInitialized);

        willr.Update(Make.Bar(11m, 8m, 9m));
        Assert.True(willr.IsInitialized);
        Assert.Equal(-75m, willr.Value);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(14)]
    [InlineData(21)]
    public void Every_value_matches_a_reference_computed_directly_from_the_window(int period)
    {
        // Reference: scan the last period bars for the highest high and lowest low,
        // written separately from the rolling windows the indicator keeps.
        WilliamsPercentR willr = new(period);
        Ohlcv[] bars = Series.Bars;

        for (int i = 0; i < bars.Length; i++)
        {
            willr.Update(Make.Bar(bars[i]));
            if (i < period - 1)
            {
                Assert.False(willr.IsInitialized);
                continue;
            }

            decimal highest = bars[i].High;
            decimal lowest = bars[i].Low;
            for (int j = i - period + 1; j < i; j++)
            {
                highest = Math.Max(highest, bars[j].High);
                lowest = Math.Min(lowest, bars[j].Low);
            }

            decimal range = highest - lowest;
            decimal expected = range == 0m ? -50m : -100m * (highest - bars[i].Close) / range;
            Assert.True(willr.IsInitialized);
            Check.Close(expected, willr.Value, because: $"period {period}, bar {i}");
            Assert.InRange(willr.Value, -100m, 0m);
        }
    }

    [Theory]
    [InlineData(3)]
    [InlineData(14)]
    public void It_is_the_fast_stochastic_percent_k_shifted_down_by_one_hundred(int period)
    {
        // %K = 100 * (close - LL) / (HH - LL), so %R = %K - 100 when both windows are the same length.
        WilliamsPercentR willr = new(period);
        Stochastics stoch = new(period, 1);

        foreach (Ohlcv bar in Series.Bars)
        {
            willr.Update(Make.Bar(bar));
            stoch.Update(Make.Bar(bar));
            if (willr.IsInitialized)
            {
                Check.Close(stoch.ValueK - 100m, willr.Value);
            }
        }
    }

    [Fact]
    public void UpdateRaw_uses_the_value_as_high_low_and_close()
    {
        // 10, 20, 15: highest 20, lowest 10, close 15 -> -100 * 5 / 10 = -50.
        WilliamsPercentR willr = new(3);
        willr.UpdateRaw(10m);
        willr.UpdateRaw(20m);
        willr.UpdateRaw(15m);
        Assert.True(willr.IsInitialized);
        Check.Close(-50m, willr.Value);

        // 20, 15, 20: close at the highest value -> 0.
        willr.UpdateRaw(20m);
        Check.Close(0m, willr.Value);
    }

    [Fact]
    public void A_window_that_goes_flat_after_moving_reads_minus_fifty_and_recovers()
    {
        WilliamsPercentR willr = new(2);
        willr.Update(12m, 8m, 12m);
        willr.Update(12m, 8m, 8m);
        Check.Close(-100m, willr.Value);

        willr.Update(5m, 5m, 5m);
        willr.Update(5m, 5m, 5m);
        Assert.Equal(-50m, willr.Value);

        // The flat bars leave the window: (5,5,5) and (9,6,9) -> highest 9, lowest 5, close 9 -> 0.
        willr.Update(9m, 6m, 9m);
        Check.Close(0m, willr.Value);
    }
}
