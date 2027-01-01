namespace SegregatedCarry.Tests;

/// <summary>The parabolic squeeze: LaR on against LaR off on identical data.</summary>
public sealed class SqueezeTests
{
    private static World Squeeze(string gain, int hours) => new()
    {
        Hours = 200 + hours + 200, Spot = Paths.Ramp(200, hours, Paths.Dec(gain)), Basis = _ => 0m,
    };

    private static (Outcome On, Outcome Off) Both(string gain, int hours)
    {
        World world = Squeeze(gain, hours);
        return (world.Run(), world.Run(c => c with { Lar = false }));
    }

    // +200 % within one to six weeks. End equity is NOT compared: the orphan spot sold high can leave the naive book ahead.
    [Theory]
    [InlineData(168)]
    [InlineData(336)]
    [InlineData(504)]
    [InlineData(1008)]
    public void Plus_200_percent_in_weeks_lar_survives_and_without_lar_is_liquidated(int hours)
    {
        (Outcome on, Outcome off) = Both("2", hours);
        on.AssertClean();
        off.AssertClean();
        Assert.Empty(on.Result.Liquidations);
        Assert.NotEmpty(on.Parsed("lar_trim"));
        Assert.NotEmpty(off.Result.Liquidations);
        Assert.Empty(off.Parsed("lar_trim"));
        Assert.True(on.EndEquity > 98_000m, $"hedged book lost: {on.EndEquity}");
    }

    // harsher speeds; the data up to the first liquidation are identical
    [Theory]
    [InlineData("1", 24)]
    [InlineData("1", 72)]
    [InlineData("2", 48)]
    [InlineData("2", 96)]
    [InlineData("3", 72)]
    [InlineData("3", 168)]
    [InlineData("5", 168)]
    [InlineData("5", 336)]
    public void Fast_squeezes_over_days_are_survived_hour_by_hour(string gain, int hours)
    {
        (Outcome on, Outcome off) = Both(gain, hours);
        on.AssertClean();
        off.AssertClean();
        Assert.Empty(on.Result.Liquidations);
        Assert.NotEmpty(off.Result.Liquidations);
    }

    // The honest limit: LaR acts on closes, one bar late. A jump inside one bar beyond the buffer cannot be survived.
    [Theory]
    [InlineData("0.9")]
    [InlineData("1.0")]
    [InlineData("1.5")]
    public void A_one_bar_jump_beyond_the_buffer_liquidates_even_with_lar(string jump)
    {
        var world = new World { Hours = 400, Basis = _ => 0m, Spot = k => k < 200 ? Paths.Calm(k) : 100m * (1m + Paths.Dec(jump)) };
        Outcome o = world.Run();
        o.AssertClean();
        Assert.NotEmpty(o.Result.Liquidations);
        Assert.InRange(Paths.HourOf(o.Result.Liquidations[0].Timestamp), 199, 200);
        Assert.NotEmpty(o.Parsed("repair")); // the orphan spot is sold
        Assert.All(o.Parsed("enter").Where(e => e.Hour > 200), e => Assert.True(e.Hour >= 224, "re-entered inside the cooldown"));
    }

    // buffer of a fresh entry is ~0.67: a smaller one-bar jump is survived
    [Theory]
    [InlineData("0.2")]
    [InlineData("0.4")]
    [InlineData("0.55")]
    public void A_one_bar_jump_inside_the_buffer_is_survived(string jump)
    {
        var world = new World { Hours = 400, Basis = _ => 0m, Spot = k => k < 200 ? Paths.Calm(k) : 100m * (1m + Paths.Dec(jump)) };
        Outcome o = world.Run();
        o.AssertClean();
        Assert.Empty(o.Result.Liquidations);
    }

    [Fact]
    public void A_wick_beyond_the_buffer_that_closes_flat_liquidates_despite_lar()
    {
        var world = new World { PerpHigh = k => k == 200 ? 250m : null };
        Outcome o = world.Run();
        o.AssertClean();
        Assert.Single(o.Result.Liquidations);
    }
}
