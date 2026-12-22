using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// Botes & Siepman's Vortex Indicator (2010):
// VM+ = |High - Prior Low|, VM- = |Low - Prior High|,
// TR  = max(High - Low, |High - Prior Close|, |Low - Prior Close|).
// Over N bar-to-bar transitions (N + 1 bars): VI+ = Sum(VM+) / Sum(TR), VI- = Sum(VM-) / Sum(TR), Value = VI+ - VI-.
public class VortexIndicatorTests
{
    [Fact]
    public void Values_match_a_hand_computed_table_with_gaps()
    {
        // Period = 3 (4 bars required to initialize)
        // idx  H   L   C   VM+  VM-  TR    Sum(VM+) Sum(VM-) Sum(TR)  VI+     VI-     Value
        //  0  10   8   9    -    -    -      -        -        -       -       -       -
        //  1  12   9  11    4    1    3      -        -        -       -       -       -
        //  2  15  13  14    6    1    4      -        -        -       -       -       -   (gap up: |15-11|=4 > 15-13=2)
        //  3  11   7   8    2    8    7     12       10       14     12/14   10/14    2/14  (gap down: |7-14|=7 > 11-7=4)
        //  4  10   6   7    3    5    4     11       14       15     11/15   14/15   -3/15
        //  5  12  10  11    6    0    5     11       13       16     11/16   13/16   -2/16
        VortexIndicator vortex = new(3);

        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 15m, low: 13m, close: 14m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.True(vortex.IsInitialized);
        Check.Close(12m / 14m, vortex.PlusVi);
        Check.Close(10m / 14m, vortex.MinusVi);
        Check.Close(2m / 14m, vortex.Value);

        vortex.Update(Make.Bar(high: 10m, low: 6m, close: 7m));
        Check.Close(11m / 15m, vortex.PlusVi);
        Check.Close(14m / 15m, vortex.MinusVi);
        Check.Close(-0.2m, vortex.Value);

        vortex.Update(Make.Bar(high: 12m, low: 10m, close: 11m));
        Assert.Equal(0.6875m, vortex.PlusVi);
        Assert.Equal(0.8125m, vortex.MinusVi);
        Assert.Equal(-0.125m, vortex.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(14)]
    [InlineData(25)]
    public void Values_match_the_naive_reference_on_the_bar_series(int period)
    {
        (decimal?[] plusVi, decimal?[] minusVi) = Reference.Vortex(Series.Bars, period);
        VortexIndicator vortex = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(plusVi[i].HasValue, vortex.IsInitialized);
            if (plusVi[i] is { } expectedPlus)
            {
                decimal expectedMinus = minusVi[i]!.Value;
                Check.Close(expectedPlus, vortex.PlusVi, because: $"VI+, index {i}");
                Check.Close(expectedMinus, vortex.MinusVi, because: $"VI-, index {i}");
                Check.Close(expectedPlus - expectedMinus, vortex.Value, because: $"Value, index {i}");
            }
        }
    }

    [Fact]
    public void Flat_zero_range_bars_produce_zero_without_throwing()
    {
        VortexIndicator vortex = new(3);
        for (int i = 0; i < 6; i++)
        {
            vortex.Update(Make.Bar(high: 100m, low: 100m, close: 100m));
        }

        Assert.True(vortex.IsInitialized);
        Assert.Equal(0m, vortex.PlusVi);
        Assert.Equal(0m, vortex.MinusVi);
        Assert.Equal(0m, vortex.Value);
    }

    [Fact]
    public void Small_decimals_survive_eviction_of_a_large_spike()
    {
        VortexIndicator vortex = new(2);
        // Baseline and a huge gap spike that forces WindowTotal exact accumulation.
        // Construct bars with PricePrecision = 14 so micro-decimals are not rounded by Make.Bar (precision 4).
        vortex.Update(PreciseBar(high: 1m, low: 1m, close: 1m));
        vortex.Update(PreciseBar(high: 10000000000000m, low: 10000000000000m, close: 10000000000000m));
        // Evict the spike with tiny micro-decimal movements.
        vortex.Update(PreciseBar(high: 0.00000000000003m, low: 0.00000000000001m, close: 0.00000000000002m));
        vortex.Update(PreciseBar(high: 0.00000000000005m, low: 0.00000000000002m, close: 0.00000000000004m));
        vortex.Update(PreciseBar(high: 0.00000000000006m, low: 0.00000000000004m, close: 0.00000000000005m));

        // Transition 3: prev (0.03, 0.01, 0.02) -> curr (0.05, 0.02, 0.04) * 1e-12: VM+=4, VM-=1, TR=3
        // Transition 4: prev (0.05, 0.02, 0.04) -> curr (0.06, 0.04, 0.05) * 1e-12: VM+=4, VM-=1, TR=2
        // Sums: VM+=8, VM-=2, TR=5 -> VI+=1.6, VI-=0.4, Value=1.2
        Assert.True(vortex.IsInitialized);
        Check.Close(1.6m, vortex.PlusVi);
        Check.Close(0.4m, vortex.MinusVi);
        Check.Close(1.2m, vortex.Value);

        static Bar PreciseBar(decimal high, decimal low, decimal close) =>
            new(
                Make.CandleSeries,
                new Price(close, 14),
                new Price(high, 14),
                new Price(low, 14),
                new Price(close, 14),
                new Quantity(1m, 3),
                Make.Epoch2024,
                Make.Epoch2024);
    }

    [Fact]
    public void It_becomes_initialized_on_bar_N_plus_one()
    {
        VortexIndicator vortex = new(3);
        for (int i = 1; i <= 3; i++)
        {
            vortex.Update(Make.Bar(high: i + 1m, low: i - 1m, close: i));
            Assert.True(vortex.HasInputs);
            Assert.False(vortex.IsInitialized, $"after {i} bars");
        }

        vortex.Update(Make.Bar(high: 5m, low: 3m, close: 4m));
        Assert.True(vortex.IsInitialized);
    }

    [Fact]
    public void A_period_of_one_initializes_on_the_second_bar()
    {
        VortexIndicator vortex = new(1);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.False(vortex.IsInitialized);

        vortex.Update(Make.Bar(high: 12m, low: 10m, close: 11m));
        Assert.True(vortex.IsInitialized);
        // VM+ = |12-8| = 4, VM- = |10-10| = 0, TR = max(2, 3, 1) = 3
        Check.Close(4m / 3m, vortex.PlusVi);
        Assert.Equal(0m, vortex.MinusVi);
        Check.Close(4m / 3m, vortex.Value);
    }

    [Fact]
    public void Non_positive_periods_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new VortexIndicator(-3));
    }

    [Fact]
    public void Non_bar_inputs_are_refused()
    {
        VortexIndicator vortex = new();
        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(100m));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Quote(bid: 99m, ask: 101m)));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Trade(100m)));
    }

    [Fact]
    public void Reset_restores_initial_state_and_replays_identically()
    {
        VortexIndicator vortex = new(3);
        List<(decimal, decimal, decimal)> first = [];
        for (int i = 0; i < 12; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            first.Add((vortex.PlusVi, vortex.MinusVi, vortex.Value));
        }

        vortex.Reset();
        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal(0m, vortex.PlusVi);
        Assert.Equal(0m, vortex.MinusVi);
        Assert.Equal(0m, vortex.Value);

        for (int i = 0; i < 12; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));
            Assert.Equal(first[i], (vortex.PlusVi, vortex.MinusVi, vortex.Value));
        }
    }

    [Fact]
    public void Factory_builds_default_and_custom_period_and_rejects_invalid_period()
    {
        BuiltinIndicatorFactory factory = new();
        VortexIndicator defaultVortex = Assert.IsType<VortexIndicator>(factory.Create("VORTEX", new Dictionary<string, string>()));
        Assert.Equal(14, defaultVortex.Period);
        Assert.Equal("VORTEX(14)", defaultVortex.Name);

        VortexIndicator customVortex = Assert.IsType<VortexIndicator>(factory.Create("vortex", new Dictionary<string, string> { ["period"] = "7" }));
        Assert.Equal(7, customVortex.Period);
        Assert.Equal("VORTEX(7)", customVortex.Name);

        Assert.Throws<ArgumentOutOfRangeException>(() => factory.Create("VORTEX", new Dictionary<string, string> { ["period"] = "0" }));
    }
}
