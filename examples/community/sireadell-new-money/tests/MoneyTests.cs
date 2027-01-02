namespace Sireadell.NewMoney.Tests;

public sealed class MoneyTests
{
    private static int One(decimal? p0, decimal? p1, decimal? n0, decimal? n1, Mode mode = Mode.Rule, int before = 0) =>
        Money.Directions(new Week([p0], [n0]), new Week([p1], [n1]), [before], mode)[0];

    [Theory]
    [InlineData(100, 110, 50, 60, 1)]
    [InlineData(100, 90, 50, 60, -1)]
    [InlineData(100, 110, 50, 40, 0)]
    [InlineData(100, 90, 50, 40, 0)]
    public void A_move_counts_only_if_contracts_were_added(int p0, int p1, int n0, int n1, int expected) => Assert.Equal(expected, One(p0, p1, n0, n1));

    [Theory]
    [InlineData(100, 110, 50, 60)]
    [InlineData(100, 90, 50, 60)]
    [InlineData(100, 110, 50, 40)]
    [InlineData(100, 90, 50, 40)]
    public void The_two_halves_make_up_the_control_that_follows_every_move(int p0, int p1, int n0, int n1)
    {
        int rule = One(p0, p1, n0, n1);
        int tired = One(p0, p1, n0, n1, Mode.Tired);
        Assert.Equal(0, rule * tired);
        Assert.Equal(Math.Sign(p1 - p0), One(p0, p1, n0, n1, Mode.Any));
        Assert.Equal(One(p0, p1, n0, n1, Mode.Any), rule + tired);
    }

    [Fact]
    public void An_unchanged_count_is_not_growth_and_an_unchanged_price_no_direction()
    {
        Assert.Equal(0, One(100, 110, 50, 50));
        Assert.Equal(1, One(100, 110, 50, 50, Mode.Tired));
        Assert.Equal(0, One(100, 100, 50, 60));
    }

    [Fact]
    public void A_coin_with_a_missing_reading_keeps_its_direction()
    {
        foreach (int before in new[] { -1, 0, 1 })
        {
            Assert.Equal(before, One(null, 110, 50, 60, before: before));
            Assert.Equal(before, One(100, null, 50, 60, before: before));
            Assert.Equal(before, One(100, 110, null, 60, before: before));
            Assert.Equal(before, One(100, 110, 50, null, before: before));
        }
    }

    [Fact]
    public void Coins_do_not_affect_each_other()
    {
        Week then = new([100, 100, 100], [50, 50, 50]);
        Assert.Equal([1, -1, 0], Money.Directions(then, new Week([110, 90, 110], [60, 60, 40]), [0, 0, 0], Mode.Rule));
    }
}
