using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = 100 * (EMA3(t) / EMA3(t-1) - 1), using three successive Engine EMAs of equal period.
public class TrixTests
{
    [Fact]
    public void Worked_example_matches_exact_value_12_point_5()
    {
        Trix trix = new(3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        // Alpha = 2 / (3 + 1) = 0.5 -> EMA1 = 12, EMA2 = 10, EMA3 = 9; previous EMA3 = 8.
        trix.UpdateRaw(16m);

        Assert.True(trix.IsInitialized);
        Check.Close(12.5m, trix.Value, because: "100 * (9/8 - 1) = 12.5");
    }

    [Fact]
    public void Matches_three_independent_emas_on_long_series()
    {
        const int period = 5;
        Trix trix = new(period);
        ExponentialMovingAverage e1 = new(period);
        ExponentialMovingAverage e2 = new(period);
        ExponentialMovingAverage e3 = new(period);
        decimal prev = 0m;
        bool hasPrev = false;

        for (int i = 0; i < Series.Closes.Length; i++)
        {
            decimal c = Series.Closes[i];
            trix.UpdateRaw(c);
            e1.UpdateRaw(c);
            e2.UpdateRaw(e1.Value);
            e3.UpdateRaw(e2.Value);

            bool shouldInit = hasPrev && e3.IsInitialized && prev != 0m;
            Assert.Equal(shouldInit, trix.IsInitialized);
            if (shouldInit)
            {
                decimal want = (e3.Value - prev) / prev * 100m;
                Check.Close(want, trix.Value, because: $"index {i}");
            }
            else
            {
                Assert.Equal(0m, trix.Value);
            }

            prev = e3.Value;
            hasPrev = true;
        }
    }

    [Fact]
    public void Warmup_and_zero_previous_value_do_not_initialize()
    {
        Trix trix = new(3);

        // First input seeds EMA1=EMA2=EMA3=0; second & third still warming up.
        trix.UpdateRaw(0m);
        Assert.True(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(0m);
        Assert.False(trix.IsInitialized);

        // Third input completes EMA count=3, but previous EMA3 is 0 so division is skipped.
        trix.UpdateRaw(10m);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        // Fourth input now has a non-zero previous EMA3.
        trix.UpdateRaw(10m);
        Assert.True(trix.IsInitialized);
        Assert.True(trix.Value > 0m);
    }

    [Fact]
    public void Constant_series_gives_zero_after_warmup()
    {
        Trix trix = new(4);
        for (int i = 0; i < 10; i++)
        {
            trix.UpdateRaw(25.5m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void Reset_restores_initial_state()
    {
        Trix trix = new(3);
        for (int i = 0; i < 8; i++)
        {
            trix.UpdateRaw(i == 7 ? 16m : 8m);
        }
        Assert.True(trix.IsInitialized);
        Assert.NotEqual(0m, trix.Value);

        trix.Reset();
        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void Period_less_than_one_throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(-3));
    }

    [Fact]
    public void Factory_creates_trix_with_period_and_default()
    {
        BuiltinIndicatorFactory factory = new();
        Assert.Contains("TRIX", factory.Names);

        Trix def = Assert.IsType<Trix>(factory.Create("TRIX", new Dictionary<string, string>()));
        Assert.Equal(Trix.DefaultPeriod, def.Period);

        Trix custom = Assert.IsType<Trix>(factory.Create("trix", new Dictionary<string, string> { ["period"] = "3" }));
        Assert.Equal(3, custom.Period);
    }
}
