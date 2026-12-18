namespace Bytex.Indicators.Tests;

// TRIX (Hutson): 100 * (EMA3_t / EMA3_{t-1} - 1), EMA3 = EMA(EMA(EMA(close))).
// Expected values below are derived by hand from the engine EMA rule (seed = first input, alpha = 2 / (N + 1)),
// independently of the implementation.
public class TrixTests
{
    [Fact]
    public void The_starter_issue_example_gives_12_point_5()
    {
        // N = 3, alpha = 0.5. Seven closes of 8 leave all three EMAs at 8.
        // Close 16: EMA1 = 0.5*16 + 0.5*8 = 12; EMA2 = 0.5*12 + 0.5*8 = 10; EMA3 = 0.5*10 + 0.5*8 = 9.
        // TRIX = 100 * (9/8 - 1) = 12.5
        Trix trix = new(3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        trix.UpdateRaw(16m);

        Assert.Equal(9m, trix.TripleEma);
        Assert.Equal(12.5m, trix.Value);
        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void A_hand_computed_table_matches_for_period_3()
    {
        // alpha = 0.5
        // x      10      12        11         13
        // EMA1   10      11        11         12
        // EMA2   10      10.5      10.75      11.375
        // EMA3   10      10.25     10.5       10.9375
        // TRIX   -       2.5       100*(10.5/10.25-1)        100*(10.9375/10.5-1)
        Trix trix = new(3);
        trix.UpdateRaw(10m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(12m);
        Assert.Equal(2.5m, trix.Value);

        trix.UpdateRaw(11m);
        Assert.Equal(10.5m, trix.TripleEma);
        Assert.Equal(100m * (10.5m / 10.25m - 1m), trix.Value);

        trix.UpdateRaw(13m);
        Assert.Equal(10.9375m, trix.TripleEma);
        Assert.Equal(100m * (10.9375m / 10.5m - 1m), trix.Value);
    }

    [Fact]
    public void A_constant_series_gives_zero_once_a_previous_value_exists()
    {
        Trix trix = new(5);
        for (int i = 0; i < 20; i++)
        {
            trix.UpdateRaw(42m);
        }

        Assert.Equal(0m, trix.Value);
        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void It_reports_its_first_value_on_the_second_input()
    {
        Trix trix = new(4);
        trix.UpdateRaw(5m);
        Assert.True(trix.HasInputs);
        Assert.False(trix.IsInitialized);

        trix.UpdateRaw(6m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(2, trix.Count);
    }

    [Fact]
    public void A_zero_previous_triple_ema_keeps_the_previous_value()
    {
        // Prices of zero make every EMA zero, so the percentage change is undefined and the value stays 0.
        Trix trix = new(3);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);

        Assert.Equal(0m, trix.Value);
        Assert.False(trix.IsInitialized);

        // The previous triple EMA is still zero here, so the change stays undefined.
        trix.UpdateRaw(4m);
        Assert.Equal(0m, trix.Value);
        Assert.False(trix.IsInitialized);

        // Now the previous triple EMA is non-zero and the first defined value is reported.
        trix.UpdateRaw(4m);
        Assert.True(trix.IsInitialized);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(period));
    }

    [Fact]
    public void Reset_clears_all_three_emas_and_the_previous_value()
    {
        Trix trix = new(3);
        trix.UpdateRaw(100m);
        trix.UpdateRaw(50m);
        trix.UpdateRaw(70m);

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        Assert.Equal(0, trix.Count);

        // After a reset the starter example must reproduce exactly.
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        trix.UpdateRaw(16m);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void The_factory_creates_trix_under_its_documented_name()
    {
        BuiltinIndicatorFactory factory = new();
        var created = factory.Create("TRIX", new Dictionary<string, string>());
        Assert.IsType<Trix>(created);
        Assert.Equal("TRIX(15)", created.Name);

        var custom = factory.Create("trix", new Dictionary<string, string> { ["period"] = "9" });
        Assert.Equal("TRIX(9)", custom.Name);
    }
}
