using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// The Vortex indicator (Botes and Siepman, 2010). Between two consecutive bars:
//   VM+ = |high - previous low|, VM- = |low - previous high|,
//   TR  = max(high - low, |high - previous close|, |low - previous close|).
// VI+ = sum of the last N VM+ / sum of the last N TR, and VI- the same with VM-. N moves need N + 1 bars.
public class VortexIndicatorTests
{
    [Fact]
    public void Both_lines_match_a_series_worked_out_by_hand()
    {
        VortexIndicator vortex = new(2);

        // Bar 1 only provides the reference prices.
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        Assert.Equal((0m, 0m), (vortex.PlusVi, vortex.MinusVi));

        // Bar 2: VM+ = |12 - 8| = 4, VM- = |9 - 10| = 1, TR = max(3, 3, 0) = 3.
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));

        // Bar 3: VM+ = |13 - 9| = 4, VM- = |10 - 12| = 2, TR = max(3, 2, 1) = 3. Sums 8, 3 and 6.
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.Equal(8m / 6m, vortex.PlusVi);
        Assert.Equal(0.5m, vortex.MinusVi);

        // Bar 4: VM+ = |11 - 10| = 1, VM- = |7 - 13| = 6, TR = max(4, 1, 5) = 5, taken from the previous close.
        // Bar 2 leaves the window: sums 4 + 1 = 5, 2 + 6 = 8 and 3 + 5 = 8.
        vortex.Update(Make.Bar(high: 11m, low: 7m, close: 8m));
        Assert.Equal(0.625m, vortex.PlusVi);
        Assert.Equal(1m, vortex.MinusVi);

        // Bar 5 gaps up: VM+ = |16 - 7| = 9, VM- = |14 - 11| = 3, TR = max(2, 8, 6) = 8.
        // Bar 3 leaves the window: sums 1 + 9 = 10, 6 + 3 = 9 and 5 + 8 = 13.
        vortex.Update(Make.Bar(high: 16m, low: 14m, close: 15m));
        Assert.Equal(10m / 13m, vortex.PlusVi);
        Assert.Equal(9m / 13m, vortex.MinusVi);

        // Bar 6 gaps down below bar 5's low: VM+ = |12 - 14| = 2, VM- = |10 - 16| = 6, TR = max(2, 3, 5) = 5.
        // Bar 4 leaves the window: sums 9 + 2 = 11, 3 + 6 = 9 and 8 + 5 = 13.
        vortex.Update(Make.Bar(high: 12m, low: 10m, close: 11m));
        Assert.Equal(11m / 13m, vortex.PlusVi);
        Assert.Equal(9m / 13m, vortex.MinusVi);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(14)]
    public void Every_value_reported_as_initialized_matches_a_from_scratch_evaluation(int period)
    {
        (decimal?[] plus, decimal?[] minus) = Reference.Vortex(Series.Bars, period);
        VortexIndicator vortex = new(period);

        for (int i = 0; i < Series.Bars.Length; i++)
        {
            vortex.Update(Make.Bar(Series.Bars[i]));

            Assert.Equal(plus[i] is not null, vortex.IsInitialized);
            if (vortex.IsInitialized)
            {
                Check.Close(plus[i]!.Value, vortex.PlusVi, because: $"VI+, index {i}");
                Check.Close(minus[i]!.Value, vortex.MinusVi, because: $"VI-, index {i}");
            }
        }
    }

    [Fact]
    public void Mirrored_prices_swap_the_two_lines()
    {
        // Reflecting every price in a constant turns each upward move into the same downward one.
        VortexIndicator original = new(5);
        VortexIndicator mirrored = new(5);

        foreach (Ohlcv bar in Series.Bars)
        {
            original.Update(bar.High, bar.Low, bar.Close);
            mirrored.Update(200m - bar.Low, 200m - bar.High, 200m - bar.Close);

            Assert.Equal((original.PlusVi, original.MinusVi), (mirrored.MinusVi, mirrored.PlusVi));
        }
    }

    [Fact]
    public void Bars_without_any_range_never_make_it_ready()
    {
        VortexIndicator vortex = new(3);
        for (int i = 0; i < 12; i++)
        {
            vortex.Update(Make.Bar(high: 5m, low: 5m, close: 5m));
        }

        Assert.True(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.PlusVi, vortex.MinusVi));
    }

    [Fact]
    public void It_loses_readiness_while_the_window_holds_no_true_range_and_recovers()
    {
        VortexIndicator vortex = new(1);
        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.True(vortex.IsInitialized);

        // One price at the previous close: TR = 0 while VM+ = |11 - 9| and VM- = |11 - 12| are not.
        vortex.Update(Make.Bar(high: 11m, low: 11m, close: 11m));
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.PlusVi, vortex.MinusVi));

        // VM+ = |13 - 11| = 2, VM- = |10 - 11| = 1, TR = 3.
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vortex.IsInitialized);
        Assert.Equal(2m / 3m, vortex.PlusVi);
        Assert.Equal(1m / 3m, vortex.MinusVi);
    }

    [Fact]
    public void It_refuses_a_price_without_a_range()
    {
        // From single prices both movements and the true range are the same number, so both lines would always read one.
        VortexIndicator vortex = new(2);

        Assert.Throws<NotSupportedException>(() => vortex.UpdateRaw(10m));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Quote(10m, 11m)));
        Assert.Throws<NotSupportedException>(() => vortex.Update(Make.Trade(10m)));
        Assert.False(vortex.HasInputs);
    }

    [Fact]
    public void Reset_forgets_the_previous_bar_and_the_window()
    {
        VortexIndicator vortex = new(2);
        for (int i = 0; i < 8; i++)
        {
            vortex.Update(Make.Bar(high: 1000m - 10m * i, low: 990m - 10m * i, close: 995m - 10m * i));
        }

        vortex.Reset();

        Assert.False(vortex.HasInputs);
        Assert.False(vortex.IsInitialized);
        Assert.Equal((0m, 0m), (vortex.PlusVi, vortex.MinusVi));

        vortex.Update(Make.Bar(high: 10m, low: 8m, close: 9m));
        vortex.Update(Make.Bar(high: 12m, low: 9m, close: 11m));
        Assert.False(vortex.IsInitialized);
        vortex.Update(Make.Bar(high: 13m, low: 10m, close: 12m));
        Assert.True(vortex.IsInitialized);
        Assert.Equal((8m / 6m, 0.5m), (vortex.PlusVi, vortex.MinusVi));
    }

    [Fact]
    public void A_comma_decimal_culture_changes_neither_the_name_nor_the_values()
    {
        VortexIndicator invariant = Run();
        VortexIndicator hostile;
        using (new CommaDecimalCulture())
        {
            hostile = Run();
        }

        Assert.Equal("VORTEX(5)", hostile.Name);
        Assert.Equal((invariant.PlusVi, invariant.MinusVi), (hostile.PlusVi, hostile.MinusVi));

        static VortexIndicator Run()
        {
            VortexIndicator vortex = Assert.IsType<VortexIndicator>(new BuiltinIndicatorFactory().Create(
                "VORTEX", new Dictionary<string, string> { ["period"] = "5" }));
            foreach (Ohlcv bar in Series.Bars)
            {
                vortex.Update(Make.Bar(bar));
            }

            return vortex;
        }
    }
}
