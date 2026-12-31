using Xunit;

namespace Chuyyakamil.ResidualMomentum.Tests;

public sealed class BookRulesTests
{
    [Theory]
    [InlineData(0, 1.49, true, 0)]
    [InlineData(0, 1.5, true, 1)]
    [InlineData(0, -1.5, true, -1)]
    [InlineData(0, 2.0, false, 0)]
    [InlineData(1, 0.1, true, 1)]
    [InlineData(1, 0.0, true, 0)]
    [InlineData(1, -0.1, true, 0)]
    [InlineData(1, -1.5, true, -1)]
    [InlineData(1, -1.5, false, 0)]
    [InlineData(-1, -0.1, false, -1)]
    [InlineData(-1, 0.1, false, 0)]
    public void Side_opens_at_the_entry_and_closes_at_zero(int side, double tStat, bool mayOpen, int expected) =>
        Assert.Equal(expected, BookRules.NextSide(side, (decimal)tStat, 1.5m, mayOpen));

    [Fact]
    public void Gate_reads_the_average()
    {
        Assert.True(BookRules.GateOpen([0.5m, 0.9m], 0.70m));
        Assert.False(BookRules.GateOpen([0.5m, 0.92m], 0.70m));
        Assert.False(BookRules.GateOpen([], 1m));
    }

    // 0.12 / sqrt(4) = 0.06 a year per coin. A daily 0.0628109... is 1.2 a year, so 0.05 of equity.
    [Fact]
    public void Weight_is_the_risk_slice_over_yearly_residual_volatility()
    {
        decimal daily = 1.2m / 19.1049731745428m;

        Assert.Equal(0.05m, BookRules.Weight(1, daily, 0.12m, 4, 0.10m), 10);
        Assert.Equal(-0.05m, BookRules.Weight(-1, daily, 0.12m, 4, 0.10m), 10);
        Assert.Equal(-0.10m, BookRules.Weight(-1, daily / 10m, 0.12m, 4, 0.10m));
    }

    [Fact]
    public void Hedge_cancels_the_summed_beta() =>
        Assert.Equal(-0.02m, BookRules.Hedge([(0.10m, 1.2m), (-0.08m, 1.25m)]));

    [Fact]
    public void Gross_is_scaled_only_above_the_limit()
    {
        Assert.Equal(1m, BookRules.GrossScale([1m, -1m], 2m));
        Assert.Equal(0.5m, BookRules.GrossScale([1m, -2m, 1m], 2m));
    }

    [Fact]
    public void Stop_ignores_the_part_btc_explains()
    {
        // Down 20% with BTC down 15% at beta 1.2 is 2% of its own loss: 0.67 daily deviations of 3%.
        Assert.False(BookRules.StopHit(1, -0.20m, -0.15m, 1.2m, 0.03m, 4m));

        // The same fall with BTC flat is 6.67 deviations.
        Assert.True(BookRules.StopHit(1, -0.20m, 0m, 1.2m, 0.03m, 4m));
        Assert.True(BookRules.StopHit(-1, 0.12m, 0m, 1.2m, 0.03m, 4m));
        Assert.False(BookRules.StopHit(-1, 0.1199m, 0m, 1.2m, 0.03m, 4m));
    }

    [Fact]
    public void Brake_holds_for_the_pause_and_then_measures_from_the_new_equity()
    {
        DrawdownBrake brake = new(0.15m, 100);

        Assert.False(brake.Update(1000m, 1));
        Assert.False(brake.Update(1200m, 2));
        Assert.False(brake.Update(1020.01m, 3));
        Assert.True(brake.Update(1020m, 4));
        Assert.True(brake.Update(1500m, 103));
        Assert.False(brake.Update(1010m, 104));
        Assert.Equal(1010m, brake.Peak);
        Assert.False(brake.Update(859m, 105));
        Assert.True(brake.Update(858.5m, 106));
    }
}
