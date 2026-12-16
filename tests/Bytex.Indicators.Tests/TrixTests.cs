using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX = 100 * (E3(t) - E3(t-1)) / E3(t-1), where E1 = EMA(price), E2 = EMA(E1), E3 = EMA(E2), every EMA seeded
// with the first value it is given and alpha = 2 / (period + 1). The third average is defined from input 3N-2,
// so the first rate of change is on input 3N-1.
public class TrixTests
{
    [Theory]
    // period 3, inputs 10..17, alpha 0.5. The first average fills on input 3, the second on input 5, the third on
    // input 7, so the first rate of change is on input 8: worked through by hand from the three EMAs.
    [InlineData(3, "10 11 12 13 14 15 16 17", "5.983154225965727563")]
    // period 2, inputs 100..106, alpha 2/3: the third average fills on input 4 and the first value lands on input 5.
    [InlineData(2, "100 101 102 103 104 105 106", "0.797564195834343761 0.898179582453420300 0.934928835312992155")]
    public void Values_match_a_hand_computed_table(int period, string inputs, string expected)
    {
        Trix trix = new(period);
        decimal[] values = Series.Parse(inputs);
        decimal[] want = Series.Parse(expected);
        int first = (3 * period) - 1;

        for (int i = 0; i < values.Length; i++)
        {
            trix.UpdateRaw(values[i]);
            if (i + 1 >= first)
            {
                Check.Close(want[i + 1 - first], trix.Value, because: $"input #{i + 1}");
            }
            else
            {
                Assert.False(trix.IsInitialized, $"initialized early on input #{i + 1}");
                Assert.Equal(0m, trix.Value);
            }
        }
    }

    [Fact]
    public void The_starter_example_reads_12_5_percent()
    {
        // The starter issue's case: period 3, seven closes of 8 and then 16. The three EMAs end at 12, 10 and 9,
        // the previous third-stage value was 8, so TRIX = 100 * (9 / 8 - 1) = 12.5.
        Trix trix = new(3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        Assert.False(trix.IsInitialized, "seven flat closes must not report a change");

        trix.UpdateRaw(16m);

        Assert.True(trix.IsInitialized);
        Check.Close(12.5m, trix.Value, because: "starter example");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(6)]
    public void Values_match_the_naive_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.Trix(closes, period);
        Trix trix = new(period);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            Assert.Equal(want[i].HasValue, trix.IsInitialized);
            if (want[i] is { } expected)
            {
                Check.Close(expected, trix.Value, because: $"index {i}");
            }
        }
    }

    [Fact]
    public void Before_three_periods_are_seen_the_value_is_zero_and_the_indicator_is_not_initialized()
    {
        Trix trix = new(2);

        foreach (decimal v in new[] { 10m, 11m, 12m, 13m })
        {
            trix.UpdateRaw(v);
            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(14m);

        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void A_flat_series_reports_no_change_rather_than_dividing_by_zero()
    {
        Trix trix = new(2);

        for (int i = 0; i < 6; i++)
        {
            trix.UpdateRaw(50m);
            Assert.Equal(0m, trix.Value);
        }

        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void Reset_returns_the_indicator_to_its_warm_up_state()
    {
        Trix trix = new(2);
        foreach (decimal v in new[] { 10m, 11m, 12m, 13m, 14m, 15m })
        {
            trix.UpdateRaw(v);
        }

        Assert.True(trix.IsInitialized);
        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(10m);
        trix.UpdateRaw(11m);
        trix.UpdateRaw(12m);
        trix.UpdateRaw(13m);
        Assert.False(trix.IsInitialized);
        trix.UpdateRaw(14m);
        Assert.True(trix.IsInitialized);
    }

    [Fact]
    public void The_name_carries_the_period()
    {
        Assert.Equal("TRIX(15)", new Trix(Trix.DefaultPeriod).Name);
        Assert.Equal("TRIX(4)", new Trix(4).Name);
    }
}
