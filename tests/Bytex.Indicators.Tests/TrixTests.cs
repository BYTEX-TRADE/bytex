namespace Bytex.Indicators.Tests;

// TRIX (Hutson, 1983): 100 * (EMA3 - EMA3_prev) / EMA3_prev, EMA3 = EMA(EMA(EMA(price))).
// Each EMA follows the engine convention (first-value seed, alpha = 2 / (period + 1)).
// Expected values below were computed independently with 50-digit decimal arithmetic.
public class TrixTests
{
    [Fact]
    public void Starter_vector_period_3()
    {
        Trix trix = new(3);
        foreach (decimal close in new decimal[] { 8m, 8m, 8m, 8m, 8m, 8m, 8m })
        {
            trix.UpdateRaw(close);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(16m);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void Values_match_independent_decimal_table()
    {
        Trix trix = new(3);
        decimal[] inputs = [10m, 11m, 13m, 12m, 15m, 14m, 18m];
        decimal[] want = [0m, 1.25m, 4.320987654320987654m, 4.142011834319526627m, 6.534090909090909091m, 5.8m, 8.349086326402016383m];
        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            Assert.True(Math.Abs(want[i] - trix.Value) < 0.000000000001m, $"index {i}: want {want[i]}, got {trix.Value}");
        }
    }

    [Fact]
    public void Period_5_last_value_matches_independent_decimal()
    {
        Trix trix = new(5);
        foreach (decimal close in new decimal[] { 100m, 102m, 101m, 105m, 103m, 108m, 107m, 112m })
        {
            trix.UpdateRaw(close);
        }

        Assert.True(Math.Abs(0.886253287653562868m - trix.Value) < 0.000000000001m, $"got {trix.Value}");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(15)]
    public void Values_match_a_naive_reference(int period)
    {
        decimal[] closes = [100m, 102m, 101m, 105m, 103m, 108m, 107m, 112m, 110m, 115m, 121m, 119m, 118m, 124m, 130m, 127m, 126m, 133m, 140m, 138m];
        decimal alpha = 2m / (period + 1m);
        decimal e1 = 0m, e2 = 0m, e3 = 0m, previous = 0m;
        bool seeded = false;
        Trix trix = new(period);
        foreach (decimal close in closes)
        {
            if (!seeded)
            {
                e1 = e2 = e3 = close;
                seeded = true;
                previous = e3;
                trix.UpdateRaw(close);
                Assert.Equal(0m, trix.Value);
                continue;
            }

            e1 = alpha * close + (1m - alpha) * e1;
            e2 = alpha * e1 + (1m - alpha) * e2;
            e3 = alpha * e2 + (1m - alpha) * e3;
            decimal want = previous == 0m ? 0m : 100m * (e3 - previous) / previous;
            previous = e3;
            trix.UpdateRaw(close);
            Assert.True(Math.Abs(want - trix.Value) < 0.000000000001m, $"period {period}: want {want}, got {trix.Value}");
        }
    }

    [Fact]
    public void Period_1_is_the_plain_one_bar_percent_change()
    {
        Trix trix = new(1);
        decimal[] inputs = [10m, 20m, 10m, 20m];
        decimal[] want = [0m, 100m, -50m, 100m];
        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            Assert.Equal(want[i], trix.Value);
        }
    }

    [Fact]
    public void Flat_series_is_zero_and_price_scale_does_not_matter()
    {
        Trix flat = new(15);
        for (int i = 0; i < 30; i++)
        {
            flat.UpdateRaw(50m);
            Assert.Equal(0m, flat.Value);
        }

        Trix small = new(3);
        Trix large = new(3);
        foreach (decimal close in new decimal[] { 10m, 11m, 13m, 12m, 15m, 14m, 18m })
        {
            small.UpdateRaw(close);
            large.UpdateRaw(close * 1000m);
            Assert.True(Math.Abs(small.Value - large.Value) < 0.000000000001m);
        }
    }

    [Fact]
    public void Zero_previous_ema3_yields_zero_not_a_division_by_zero()
    {
        Trix trix = new(3);
        trix.UpdateRaw(0m);
        Assert.Equal(0m, trix.Value);
        trix.UpdateRaw(10m);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void It_becomes_initialized_on_exactly_the_Nth_input()
    {
        Trix trix = new(4);
        for (int i = 1; i <= 3; i++)
        {
            trix.UpdateRaw(i);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized, $"after {i} inputs");
        }

        trix.UpdateRaw(4m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(4, trix.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(period));
    }

    [Fact]
    public void Reset_replays_identically()
    {
        decimal[] inputs = [10m, 11m, 13m, 12m, 15m, 14m, 18m];
        Trix trix = new(3);
        decimal[] first = new decimal[inputs.Length];
        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            first[i] = trix.Value;
        }

        trix.Reset();
        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        Assert.Equal(0, trix.Count);

        for (int i = 0; i < inputs.Length; i++)
        {
            trix.UpdateRaw(inputs[i]);
            Assert.Equal(first[i], trix.Value);
        }
    }

    [Fact]
    public void An_overflowing_update_leaves_the_state_untouched()
    {
        Trix trix = new(3);
        trix.UpdateRaw(10m);
        trix.UpdateRaw(11m);
        decimal before = trix.Value;
        int count = trix.Count;

        Assert.Throws<OverflowException>(() => trix.UpdateRaw(decimal.MaxValue));

        Assert.Equal(before, trix.Value);
        Assert.Equal(count, trix.Count);
        // The next ordinary update must equal a fresh indicator fed only the accepted inputs.
        Trix fresh = new(3);
        fresh.UpdateRaw(10m);
        fresh.UpdateRaw(11m);
        trix.UpdateRaw(13m);
        fresh.UpdateRaw(13m);
        Assert.Equal(fresh.Value, trix.Value);
    }
}
