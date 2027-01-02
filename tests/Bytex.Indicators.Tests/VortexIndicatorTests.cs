using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Vortex (Botes & Siepman, 2010): VI+ = sum(|high - previous low|) / sum(true range),
// VI- = sum(|low - previous high|) / sum(true range), over the last `period` transitions.
// Every expectation below was worked out by hand / with exact fractions from that definition,
// not read back from the implementation.
public class VortexIndicatorTests
{
    // (high, low, close)
    private static readonly (decimal High, decimal Low, decimal Close)[] Bars =
    [
        (10m, 8m, 9m),
        (12m, 9m, 11m),
        (13m, 10m, 12m),
        (11m, 9m, 10m),
        (14m, 11m, 13m),
        (15m, 12m, 14m),
        (12m, 10m, 11m),
    ];

    [Fact]
    public void Starter_vector_matches_the_definition()
    {
        // Transitions: |12-8|+|13-9| = 8 plus, |9-10|+|10-12| = 3 minus,
        // true ranges max(3,3,2)=3 and max(3,2,1)=3, summing to 6.
        VortexIndicator vortex = new(2);
        foreach ((decimal high, decimal low, decimal close) in Bars[..3])
        {
            vortex.Update(high, low, close);
        }

        Assert.True(vortex.IsInitialized);
        Check.Close(8m / 6m, vortex.Plus);
        Check.Close(3m / 6m, vortex.Minus);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Values_match_a_hand_computed_table_as_the_window_slides(int period)
    {
        // Exact fractions from the definition, one pair per initialized bar.
        (decimal Plus, decimal Minus)[] want = period == 2
            ? [(4m / 3m, 1m / 2m), (5m / 6m, 1m), (6m / 7m, 4m / 7m), (9m / 7m, 2m / 7m), (4m / 7m, 1m)]
            : [(1m, 7m / 9m), (1m, 3m / 5m), (1m, 3m / 5m), (9m / 11m, 7m / 11m)];

        VortexIndicator vortex = new(period);
        int seen = 0;
        foreach ((decimal high, decimal low, decimal close) in Bars)
        {
            vortex.Update(high, low, close);
            if (!vortex.IsInitialized)
            {
                continue;
            }

            Check.Close(want[seen].Plus, vortex.Plus, because: $"bar {seen} plus");
            Check.Close(want[seen].Minus, vortex.Minus, because: $"bar {seen} minus");
            seen++;
        }

        Assert.Equal(want.Length, seen);
    }

    [Fact]
    public void It_initializes_on_bar_period_plus_one_not_before()
    {
        VortexIndicator vortex = new(3);

        for (int i = 0; i < 3; i++)
        {
            vortex.Update(Bars[i].High, Bars[i].Low, Bars[i].Close);
            Assert.True(vortex.HasInputs);
            Assert.False(vortex.IsInitialized, $"after {i + 1} bars");
            Assert.Equal(0m, vortex.Plus);
            Assert.Equal(0m, vortex.Minus);
        }

        vortex.Update(Bars[3].High, Bars[3].Low, Bars[3].Close);
        Assert.True(vortex.IsInitialized);
    }

    [Fact]
    public void A_gap_counts_toward_true_range()
    {
        // One transition, period 1: plus |20-9| = 11, minus |19-10| = 9,
        // true range max(1, |20-10|, |19-10|) = 10. Without the previous close in
        // true range the denominator would be 1 and both lines would read 11 and 9.
        VortexIndicator vortex = new(1);
        vortex.Update(10m, 9m, 10m);
        vortex.Update(20m, 19m, 20m);

        Check.Close(1.1m, vortex.Plus);
        Check.Close(0.9m, vortex.Minus);
    }

    [Fact]
    public void A_flat_window_reads_zero_on_both_lines()
    {
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 3; i++)
        {
            vortex.Update(10m, 10m, 10m);
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.Plus);
        Assert.Equal(0m, vortex.Minus);
    }

    [Fact]
    public void A_steady_rise_puts_plus_above_minus_and_a_steady_fall_reverses_it()
    {
        VortexIndicator rising = new(4);
        VortexIndicator falling = new(4);
        for (int i = 0; i < 8; i++)
        {
            rising.Update(11m + i, 10m + i, 11m + i);
            falling.Update(18m - i, 17m - i, 17m - i);
        }

        Assert.True(rising.Plus > rising.Minus, $"rising {rising.Plus} vs {rising.Minus}");
        Assert.True(falling.Minus > falling.Plus, $"falling {falling.Minus} vs {falling.Plus}");
        // The two series are mirror images, so the lines swap exactly.
        Check.Close(rising.Plus, falling.Minus);
        Check.Close(rising.Minus, falling.Plus);
    }

    [Fact]
    public void Scaling_every_price_scales_nothing()
    {
        VortexIndicator plain = new(2);
        VortexIndicator scaled = new(2);
        foreach ((decimal high, decimal low, decimal close) in Bars)
        {
            plain.Update(high, low, close);
            scaled.Update(high * 1000m, low * 1000m, close * 1000m);
        }

        Check.Close(plain.Plus, scaled.Plus);
        Check.Close(plain.Minus, scaled.Minus);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(period));
    }

    [Fact]
    public void It_refuses_inputs_without_a_bar_range()
    {
        VortexIndicator vortex = new(2);

        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Quote(9m, 11m)));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Trade(10m)));
        Assert.False(vortex.HasInputs);
    }

    [Fact]
    public void Bars_feed_it_through_the_bar_overload()
    {
        VortexIndicator vortex = new(2);
        foreach ((decimal high, decimal low, decimal close) in Bars[..3])
        {
            vortex.Update(Make.Bar(high, low, close));
        }

        Check.Close(8m / 6m, vortex.Plus);
        Check.Close(0.5m, vortex.Minus);
    }

    [Fact]
    public void Reset_clears_the_window_and_the_previous_bar()
    {
        VortexIndicator vortex = new(2);
        foreach ((decimal high, decimal low, decimal close) in Bars)
        {
            vortex.Update(high, low, close);
        }

        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.Plus);
        Assert.Equal(0m, vortex.Minus);

        // A replay of the starter vector must reproduce it exactly; any surviving
        // previous bar or window entry would move these numbers.
        foreach ((decimal high, decimal low, decimal close) in Bars[..3])
        {
            vortex.Update(high, low, close);
        }

        Check.Close(8m / 6m, vortex.Plus);
        Check.Close(0.5m, vortex.Minus);
    }

    [Fact]
    public void The_factory_builds_it_by_name_with_its_period()
    {
        BuiltinIndicatorFactory factory = new();

        VortexIndicator byDefault = Assert.IsType<VortexIndicator>(
            factory.Create("VORTEX", new Dictionary<string, string>()));
        Assert.Equal(VortexIndicator.DefaultPeriod, byDefault.Period);
        Assert.Equal("VORTEX(14)", byDefault.Name);

        VortexIndicator custom = Assert.IsType<VortexIndicator>(
            factory.Create("vortex", new Dictionary<string, string> { ["period"] = "5" }));
        Assert.Equal(5, custom.Period);
    }
}
