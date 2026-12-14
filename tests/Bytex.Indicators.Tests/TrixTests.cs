using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX is the one-period percentage change of an EMA smoothed three times, so it waits for period + 1 inputs:
// the third stage is seeded with its first input but only carries a rate once it covers a full window and the
// stage before it exists.
public class TrixTests
{
    [Fact]
    public void The_worked_example_matches_an_independently_derived_value()
    {
        // Period 3 gives alpha = 0.5. On seven closes of 8 the three stages hold 8, so the change reads 0 once the
        // rate is defined. The close of 16 moves the stages to 8 + 0.5 * (16 - 8) = 12, 10 and 9, and the third
        // stage was 8 on the input before, so TRIX = 100 * (9 / 8 - 1) = 12.5.
        TripleExponentialRateOfChange trix = new(3);

        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(16m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void Before_the_third_stage_has_a_previous_value_there_is_nothing_to_report()
    {
        TripleExponentialRateOfChange trix = new(3);

        foreach (decimal value in new[] { 8m, 8m, 8m })
        {
            trix.UpdateRaw(value);

            Assert.True(trix.HasInputs);
            Assert.False(trix.IsInitialized);
            Assert.Equal(0m, trix.Value);
        }

        trix.UpdateRaw(8m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(15)]
    public void Values_match_the_naive_reference_on_a_long_series(int period)
    {
        decimal[] closes = Series.Closes;
        decimal?[] want = Reference.Trix(closes, period);
        TripleExponentialRateOfChange trix = new(period);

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
    public void A_period_of_one_reduces_to_the_plain_rate_of_change()
    {
        // With alpha = 1 every stage passes the input through, which is exactly what ROC compares with.
        decimal[] closes = Series.Closes;
        TripleExponentialRateOfChange trix = new(1);
        RateOfChange roc = new(1);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
            roc.UpdateRaw(closes[i]);

            Assert.Equal(roc.IsInitialized, trix.IsInitialized);
            Check.Close(roc.Value, trix.Value, because: $"index {i}");
        }
    }

    [Fact]
    public void A_zero_third_stage_leaves_that_step_without_a_value()
    {
        // 100 * (x / 0 - 1) is undefined, so the step is skipped rather than reported as a spurious value, the way
        // ROC skips a zero base price. With period 1 the stages are the inputs themselves.
        TripleExponentialRateOfChange trix = new(1);

        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(1m);

        Assert.True(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(1m); // the previous third stage is now 1

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void Bars_and_trades_contribute_their_price()
    {
        TripleExponentialRateOfChange fromBars = new(1);
        TripleExponentialRateOfChange fromTrades = new(1);

        foreach (Ohlcv row in Series.Bars.Take(6))
        {
            fromBars.Update(Make.Bar(row));
            fromTrades.Update(Make.Trade(row.Close));

            Assert.Equal(fromTrades.IsInitialized, fromBars.IsInitialized);
            Check.Close(fromTrades.Value, fromBars.Value);
        }
    }

    [Fact]
    public void Reset_forgets_the_stages_and_the_replay_reproduces_the_first_run()
    {
        decimal[] closes = Series.Closes;
        TripleExponentialRateOfChange trix = new(4);
        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
        }

        decimal firstRun = trix.Value;
        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);

        for (int i = 0; i < closes.Length; i++)
        {
            trix.UpdateRaw(closes[i]);
        }

        Check.Close(firstRun, trix.Value);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void A_period_below_one_is_rejected(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TripleExponentialRateOfChange(period));
    }
}
