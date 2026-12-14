using Bytex.Core.Model;
using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX convention used by this engine: three EMA stages with the same period, each seeded with the mean of its
// first `period` inputs, and the value is the one-bar percent change of the third average. The first value
// therefore arrives on input 3 * period + 1.
public class TripleExponentialRateOfChangeTests
{
    [Theory]
    // period 2, alpha 2/3, inputs 1..8. The first average is ready at input 2 (1.5) and then walks 2.5, 3.5, ...;
    // the second seeds from the first two of those (2.5, 3.5) at input 4 and walks 4.0, 5.0, ...; the third seeds
    // from the second two (4.0, 5.0) at input 6 (4.5) and then reaches 5.5 and 6.5. So TRIX is 1/4.5 and 1/5.5.
    [InlineData(2, "1 2 3 4 5 6 7 8", "0 0 0 0 0 0 22.222222222222222222222222 18.181818181818181818181818")]
    // period 1, alpha 1: every average IS the input, so TRIX is the plain one-bar rate of change; the three seeds still
    // take one input each before the third average has a previous value, so the first value lands on input 4.
    [InlineData(1, "1 2 5 10 25", "0 0 0 100 150")]
    public void Values_match_a_hand_computed_table(int period, string inputs, string expected)
    {
        TripleExponentialRateOfChange trix = new(period);
        decimal[] values = Series.Parse(inputs);
        decimal[] want = Series.Parse(expected);

        Assert.Equal(values.Length, want.Length);
        for (int i = 0; i < values.Length; i++)
        {
            trix.UpdateRaw(values[i]);
            Check.Close(want[i], trix.Value, because: $"input #{i + 1}");
        }
    }

    [Fact]
    public void It_reports_nothing_until_the_third_average_has_a_previous_value()
    {
        TripleExponentialRateOfChange trix = new(period: 3);

        for (int i = 1; i <= 9; i++)
        {
            trix.UpdateRaw(i);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(10m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(10, trix.Count);
    }

    [Fact]
    public void A_flat_series_smooths_to_a_flat_average_and_a_zero_change()
    {
        TripleExponentialRateOfChange trix = new(period: 2);

        for (int i = 0; i < 20; i++)
        {
            trix.UpdateRaw(10m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void A_falling_series_reports_a_negative_change()
    {
        TripleExponentialRateOfChange trix = new(period: 2);

        for (int i = 10; i > 0; i--)
        {
            trix.UpdateRaw(i);
        }

        Assert.True(trix.IsInitialized);
        Assert.True(trix.Value < 0m);
    }

    [Fact]
    public void Reset_puts_it_back_to_the_start()
    {
        TripleExponentialRateOfChange trix = new(period: 2);

        for (int i = 1; i <= 8; i++)
        {
            trix.UpdateRaw(i);
        }

        Assert.True(trix.IsInitialized);

        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        Assert.Equal(0, trix.Count);
    }

    [Fact]
    public void The_name_carries_the_period()
    {
        Assert.Equal("TRIX(15)", new TripleExponentialRateOfChange().Name);
        Assert.Equal("TRIX(9)", new TripleExponentialRateOfChange(9).Name);
    }
}