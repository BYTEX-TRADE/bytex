using Bytex.Indicators.Tests.Support;

namespace Bytex.Indicators.Tests;

// TRIX: one-period percentage change in the third of three successive EMAs of equal period.
public class TrixTests
{
    [Fact]
    public void The_starter_issue_example_gives_twelve_and_a_half()
    {
        // Period 3, seven closes of 8 followed by 16: the EMAs end at 12, 10 and 9, the previous
        // third EMA was 8, so TRIX = 100 * (9/8 - 1) = 12.5.
        Trix trix = new(period: 3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        trix.UpdateRaw(16m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(9m, trix.TripleEma);
        Assert.Equal(12.5m, trix.Value);
    }

    [Fact]
    public void The_first_valid_value_arrives_on_bar_period_plus_one()
    {
        Trix trix = new(period: 3);

        trix.UpdateRaw(8m);
        trix.UpdateRaw(8m);
        trix.UpdateRaw(8m);
        Assert.False(trix.IsInitialized);

        trix.UpdateRaw(8m);
        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void A_flat_series_reads_zero_and_a_falling_one_reads_negative()
    {
        Trix trix = new(period: 3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(16m);
        }

        Assert.Equal(0m, trix.Value);

        trix.UpdateRaw(8m);
        Assert.True(trix.Value < 0m);
    }

    [Fact]
    public void A_zero_previous_triple_ema_reads_zero_rather_than_infinite()
    {
        Trix trix = new(period: 2);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(0m);
        trix.UpdateRaw(10m);

        Assert.True(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
    }

    [Fact]
    public void Reset_forgets_all_three_stages()
    {
        Trix trix = new(period: 3);
        for (int i = 0; i < 7; i++)
        {
            trix.UpdateRaw(8m);
        }

        trix.UpdateRaw(16m);
        trix.Reset();

        Assert.False(trix.HasInputs);
        Assert.False(trix.IsInitialized);
        Assert.Equal(0m, trix.Value);
        Assert.Equal(0m, trix.TripleEma);
    }
}
