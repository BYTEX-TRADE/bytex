using Bytex.Core.Indicators;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = 100 * (third EMA / previous third EMA - 1), three EMAs of equal
// period in series, each seeded with its first input (alpha = 2 / (period + 1)).
// First valid observation is input 3 * period - 2.
public class TrixTests
{
    [Fact]
    public void Starter_vector_period_three()
    {
        // Seven closes of 8 leave all three EMAs at 8. The eighth close, 16,
        // with alpha 1/2 moves them to 12, 10 and 9, so TRIX is
        // 100 * (9 / 8 - 1) = 12.5 exactly.
        Trix trix = new(3);

        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
            Assert.Equal(i == 6, trix.IsInitialized);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(16m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void Hand_computed_table_period_two()
    {
        // Alpha 2/3. Inputs 3, 3, 3, 6: the stages sit at 3 until the last
        // input moves them to 5, 13/3 and 35/9. Previous third is 3, so
        // TRIX = 100 * (35/27 - 1) = 800/27 = 29.629629...
        // First valid input is 3 * 2 - 2 = 4, which is the jump bar itself.
        Trix trix = new(2);

        foreach (decimal v in new[] { 3m, 3m, 3m })
        {
            trix.UpdateRaw(v);
            Assert.False(trix.IsInitialized);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(6m);
        Assert.True(trix.IsInitialized);
        Check.Close(800m / 27m, trix.Value);
    }

    [Fact]
    public void Values_match_the_naive_reference_on_a_long_series()
    {
        const int period = 5;
        decimal[] closes = Series.Closes;
        decimal alpha = 2m / (period + 1m);

        // Independent reference: plain arrays, no engine indicator types.
        decimal[] stage1 = new decimal[closes.Length];
        decimal[] stage2 = new decimal[closes.Length];
        decimal[] stage3 = new decimal[closes.Length];
        for (int i = 0; i < closes.Length; i++)
        {
            stage1[i] = i == 0 ? closes[i] : alpha * closes[i] + (1m - alpha) * stage1[i - 1];
            stage2[i] = i == 0 ? stage1[i] : alpha * stage1[i] + (1m - alpha) * stage2[i - 1];
            stage3[i] = i == 0 ? stage2[i] : alpha * stage2[i] + (1m - alpha) * stage3[i - 1];
        }

        Trix trix = new(period);
        int firstValid = 3 * period - 2;
        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            Assert.Equal(i + 1 >= firstValid, trix.IsInitialized);
            if (i + 1 >= firstValid)
            {
                decimal want = stage3[i - 1] == 0m ? 0m : 100m * (stage3[i] / stage3[i - 1] - 1m);
                Check.Close(want, trix.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void Flat_series_reads_zero_once_initialized()
    {
        Trix trix = new(4);

        for (int i = 0; i < 20; i++)
        {
            trix.UpdateRaw(42m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void Zero_previous_third_stage_reads_zero_instead_of_dividing_by_zero()
    {
        // All-zero input keeps every stage at zero; the percentage change is
        // undefined and the documented convention is a zero reading.
        Trix trix = new(2);

        for (int i = 0; i < 6; i++)
        {
            trix.UpdateRaw(0m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void Period_one_is_the_plain_percentage_change_from_the_second_input()
    {
        Trix trix = new(1);

        trix.UpdateRaw(50m);
        Assert.False(trix.IsInitialized);

        trix.UpdateRaw(75m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(50m, trix.Value);
    }

    [Fact]
    public void Reset_clears_state_and_warm_up_starts_over()
    {
        Trix trix = new(3);
        for (int i = 0; i < 8; i++)
        {
            trix.UpdateRaw(8m);
        }

        Assert.True(trix.IsInitialized);

        trix.Reset();
        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        trix.UpdateRaw(16m);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void Period_below_one_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Trix(-3));
    }

    [Fact]
    public void Factory_creates_trix_by_name()
    {
        BuiltinIndicatorFactory factory = new();
        IIndicator created = factory.Create("TRIX", new Dictionary<string, string> { ["period"] = "3" });

        Trix trix = Assert.IsType<Trix>(created);
        Assert.Equal(3, trix.Period);
        Assert.Contains("TRIX", factory.Names);
    }
}
