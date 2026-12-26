using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = percent change of EMA(EMA(EMA(price))) over one bar. The reference
// below recomputes the triple EMA from the textbook formula with plain
// loops and shares no code with the engine indicator.
public class TrixTests
{
    private static decimal[] TripleEma(IReadOnlyList<decimal> x, int period)
    {
        decimal alpha = 2m / (period + 1);
        decimal[] stage = new decimal[x.Count];
        for (int s = 0; s < 3; s++)
        {
            decimal[] next = new decimal[x.Count];
            for (int i = 0; i < x.Count; i++)
            {
                decimal input = s == 0 ? x[i] : stage[i];
                next[i] = i == 0 ? input : alpha * input + (1m - alpha) * next[i - 1];
            }

            stage = next;
        }

        return stage;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(15)]
    public void Values_match_the_naive_triple_ema_reference(int period)
    {
        decimal[] closes = Series.Closes;
        decimal[] smoothed = TripleEma(closes, period);
        Trix trix = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            Check.Close(smoothed[i], trix.Smoothed, because: $"smoothed index {i}");
            if (i > 0 && smoothed[i - 1] != 0m)
            {
                decimal want = (smoothed[i] - smoothed[i - 1]) / smoothed[i - 1] * 100m;
                Check.Close(want, trix.Value, because: $"value index {i}");
            }
        }
    }

    [Fact]
    public void A_constant_series_gives_zero()
    {
        Trix trix = new(5);
        for (int i = 0; i < 40; i++)
        {
            trix.UpdateRaw(42m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(42m, trix.Smoothed);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void A_rising_series_gives_a_positive_value_and_falling_negative()
    {
        Trix up = new(3);
        Trix down = new(3);
        for (int i = 0; i < 30; i++)
        {
            up.UpdateRaw(100m + i);
            down.UpdateRaw(200m - i);
        }

        Assert.True(up.Value > 0m);
        Assert.True(down.Value < 0m);
    }

    [Fact]
    public void Not_initialized_until_three_periods_of_inputs()
    {
        Trix trix = new(5);
        for (int i = 0; i < 14; i++)
        {
            trix.UpdateRaw(100m + i);
            Assert.False(trix.IsInitialized);
        }

        trix.UpdateRaw(120m);
        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void Period_of_zero_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(0));
    }

    [Fact]
    public void Reset_forgets_the_smoothing()
    {
        Trix trix = new(2);
        for (int i = 0; i < 10; i++)
        {
            trix.UpdateRaw(100m + i);
        }

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        trix.UpdateRaw(50m);
        Assert.Equal(50m, trix.Smoothed);
    }

    [Fact]
    public void Factory_creates_trix_by_name()
    {
        BuiltinIndicatorFactory factory = new();
        var indicator = factory.Create("TRIX", new Dictionary<string, string> { ["period"] = "9" });
        Assert.IsType<Trix>(indicator);
        Assert.Equal(9, ((Trix)indicator).Period);
    }
}
