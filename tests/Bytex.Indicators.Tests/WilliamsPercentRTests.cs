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
}
