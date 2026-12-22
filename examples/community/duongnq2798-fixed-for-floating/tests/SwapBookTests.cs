using Bytex.Core.Model.Identifiers;

namespace FixedForFloating.Tests;

public sealed class SwapBookTests
{
    private static readonly MarketKey Perpetual = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP");
    private static readonly MarketKey Near = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT_220325");
    private static readonly MarketKey Far = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT_220624");

    [Fact]
    public void A_short_perpetual_receives_positive_funding_and_pays_negative_funding()
    {
        SwapBook book = Holding(dated: 2m);
        book.ApplyFunding(0.001m, 100m);
        Assert.Equal(0.2m, book.Profit(_ => 100m));
        book.ApplyFunding(-0.003m, 100m);
        Assert.Equal(-0.4m, book.Profit(_ => 100m));
    }

    [Fact]
    public void Profit_is_the_change_in_the_spread_less_costs()
    {
        SwapBook book = new(Perpetual);
        book.Aim(new Decision(new Swap(Near, 1), "enter"), 2m, _ => 100m);
        book.ApplyFill(Near, 2m, 101m, 0.2m);
        book.ApplyFill(Perpetual, -2m, 100m, 0.2m);

        // The premium went from 1 to 3 while both prices fell by about a third.
        Assert.Equal(3.6m, book.Profit(key => key == Near ? 70m : 67m));
    }

    [Fact]
    public void The_perpetual_hedges_what_the_dated_leg_really_filled()
    {
        SwapBook book = new(Perpetual);
        book.Aim(new Decision(new Swap(Near, 1), "enter"), 10m, _ => 100m);
        Assert.Equal([new Leg(Near, 4m), new Leg(Perpetual, -4m)], book.Plan(_ => 4m));

        // The dated order fills a quarter, the perpetual all of it.
        book.ApplyFill(Near, 1m, 100m, 0m);
        book.ApplyFill(Perpetual, -4m, 100m, 0m);
        Assert.Equal(-3m, book.Unmatched);
        Assert.Equal([new Leg(Near, 4m), new Leg(Perpetual, -1m)], book.Plan(_ => 4m));

        // And if the dated leg cannot trade at all, the excess hedge goes.
        Assert.Equal([new Leg(Perpetual, 3m)], book.Plan(_ => 0m));
    }

    [Theory]
    [InlineData(0, 0, -4)]
    [InlineData(-3, 3, -4)]
    [InlineData(-4, 4, -4)]
    public void An_unfilled_hedge_counts_against_the_next_clip(int hedged, int opening, int hedge)
    {
        SwapBook book = new(Perpetual);
        book.Aim(new Decision(new Swap(Near, 1), "enter"), 10m, _ => 100m);
        book.ApplyFill(Near, 4m, 100m, 0m);
        book.ApplyFill(Perpetual, hedged, 100m, 0m);
        Assert.Equal(new Leg(Perpetual, hedge), book.Plan(_ => 4m)[^1]);
        Assert.Equal(opening, book.Plan(_ => 4m).Where(leg => leg.Contract == Near).Sum(leg => leg.Quantity));
    }

    [Fact]
    public void Closing_waits_for_the_perpetual_too()
    {
        SwapBook book = Holding(dated: 10m);
        book.Aim(new Decision(null, "exit:carry"), 0m, _ => 100m);
        book.ApplyFill(Near, -4m, 100m, 0m);
        Assert.Equal([new Leg(Perpetual, 4m)], book.Plan(_ => 4m));
    }

    [Fact]
    public void A_roll_trades_the_dated_legs_and_leaves_the_perpetual_alone()
    {
        SwapBook book = Holding(dated: 10m);
        book.Aim(new Decision(new Swap(Far, 1), "roll"), 10m, _ => 100m);
        Assert.Equal([new Leg(Near, -4m), new Leg(Far, 4m)], book.Plan(_ => 4m));
        Assert.Equal([new Leg(Near, -2m), new Leg(Far, 2m)], book.Plan(key => key == Far ? 2m : 4m));
    }

    [Fact]
    public void Each_roll_starts_a_new_stop()
    {
        SwapBook book = Holding(dated: 10m);
        Assert.Equal(1000m, book.EntryNotional);
        book.ApplyFunding(0.01m, 100m);
        book.Aim(new Decision(new Swap(Far, 1), "roll"), 8m, _ => 100m);
        Assert.Equal(0m, book.Profit(_ => 100m));
        Assert.Equal(800m, book.EntryNotional);
    }

    [Fact]
    public void Going_flat_closes_both_legs_together()
    {
        SwapBook book = Holding(dated: 10m);
        book.Aim(new Decision(null, "exit:stop"), 0m, _ => 100m);
        Assert.Equal([new Leg(Near, -10m), new Leg(Perpetual, 10m)], book.Plan(_ => 50m));
        book.ApplyFill(Near, -10m, 100m, 0m);
        book.ApplyFill(Perpetual, 10m, 100m, 0m);
        Assert.True(book.IsFlat);
        Assert.Empty(book.Plan(_ => 50m));
    }

    private static SwapBook Holding(decimal dated)
    {
        SwapBook book = new(Perpetual);
        book.Aim(new Decision(new Swap(Near, 1), "enter"), dated, _ => 100m);
        book.ApplyFill(Near, dated, 100m, 0m);
        book.ApplyFill(Perpetual, -dated, 100m, 0m);
        return book;
    }
}
