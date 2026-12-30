namespace SegregatedCarry.Tests;

/// <summary>
/// Regression: the all-cash entry must be sized at the tick-rounded limit price the venue reserves. It used to divide by
/// close * 1.01 unrounded; when the tick rounding went up and the quantity was large, the spot leg was rejected
/// ("insufficient balance") while the perp leg filled, leaving the book naked short until the next bar.
/// </summary>
public sealed class RegressionTests
{
    // the first four round down or are exact on the 0.01 tick, the others round up
    [Theory]
    [InlineData("10.00", false)]
    [InlineData("10.40", false)]
    [InlineData("20.30", false)]
    [InlineData("100.00", false)]
    [InlineData("10.60", false)]
    [InlineData("20.60", false)]
    [InlineData("100.60", false)]
    [InlineData("10.60", true)]
    [InlineData("20.60", true)]
    [InlineData("100.60", true)]
    public void Entry_on_all_free_cash_is_accepted_at_any_tick_rounding(string price, bool unified)
    {
        var world = new World { Unified = unified, Hours = 10 * 24, Spot = _ => Paths.Dec(price), Basis = _ => 0m };
        Outcome o = world.Run();
        Assert.Empty(o.Parsed("rejected", "denied"));
        Assert.NotEmpty(o.Parsed("enter"));
        o.AssertClean();
    }

    // A liquidation through bankruptcy leaves the perp wallet negative (the engine does not floor the loss, so the size
    // is partly a simulator artifact); the 00:00 rebalancing used to ship the surviving spot cash into that hole.
    [Fact]
    public void No_transfer_goes_into_a_wallet_that_stays_bankrupt()
    {
        var world = new World { PerpHigh = k => k == 211 ? 400m : null };
        Outcome o = world.Run(Wicks.Naked);
        Assert.NotEmpty(o.Result.Liquidations);
        Assert.NotEmpty(o.Risk().Where(r => r[3] < 0m));
        Assert.DoesNotContain(o.Parsed("transfer_request"), e => e.Detail.Contains("to=BINANCEPERP", StringComparison.Ordinal) && e.Hour > 211);
    }

    // three assets sharing the cash, all with prices whose limit rounds up, including a whole-coin lot
    [Theory]
    [InlineData("10.60", false)]
    [InlineData("10.60", true)]
    [InlineData("20.60", false)]
    public void Shared_cash_entries_are_accepted_at_any_tick_rounding(string price, bool unified)
    {
        var world = new World
        {
            Unified = unified, Hours = 10 * 24, Spot = _ => Paths.Dec(price), Basis = _ => 0m,
            More = [new Coin("ETH", 3m), new Coin("SOL", 1m, 0)],
        };
        Outcome o = world.Run(c => c with { Weights = "equal" });
        Assert.Empty(o.Parsed("rejected", "denied"));
        Assert.Equal(3, o.Parsed("enter").Select(e => e.Asset).Distinct().Count());
        o.AssertClean();
    }
}
