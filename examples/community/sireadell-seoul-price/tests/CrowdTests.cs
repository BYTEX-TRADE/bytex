namespace Sireadell.SeoulPrice.Tests;

public sealed class CrowdTests
{
    private static Closes[] Flat(int coins, int days = Crowd.Usual) =>
        [.. Enumerable.Range(0, days).Select(_ => new Closes([.. Enumerable.Repeat(1000.0, coins + 1)], [.. Enumerable.Repeat(1.0, coins + 1)]))];

    [Fact]
    public void The_extra_is_the_price_in_bitcoin_in_Seoul_over_that_on_Binance()
    {
        // In Seoul the coin costs 0.022 bitcoin, on Binance 0.02. That is 10 % more.
        Closes day = new([50_000_000, 1_100_000], [40_000, 800]);
        Assert.Equal(Math.Log(1.1), Crowd.Extra(day, 1), 12);
    }

    [Fact]
    public void The_won_does_not_matter()
    {
        Random random = new(1);
        Closes[] days = Market.Wander(6, Crowd.Usual, 1);
        Closes[] other = [.. days.Select(d => { double won = 1 + random.NextDouble(); return d with { Seoul = [.. d.Seoul.Select(p => p * won)] }; })];
        double[] first = Crowd.Scores(days, Mode.Rule);
        double[] second = Crowd.Scores(other, Mode.Rule);
        for (int i = 0; i < first.Length; i++)
        {
            Assert.Equal(first[i], second[i], 10);
        }
    }

    [Fact]
    public void The_score_is_the_last_week_against_the_last_sixty_days()
    {
        Closes[] days = Flat(3);
        for (int d = Crowd.Usual - Crowd.Now; d < Crowd.Usual; d++)
        {
            days[d].Seoul[2] = 1000 * Math.E;
        }

        double[] scores = Crowd.Scores(days, Mode.Rule);
        Assert.Equal(0, scores[0], 12);
        Assert.Equal(1 - (7 / 60.0), scores[1], 12);
        Assert.Equal(0, scores[2], 12);
    }

    [Fact]
    public void A_premium_that_was_always_there_is_no_news()
    {
        Closes[] days = [.. Flat(3).Select(d => d with { Seoul = [1000, 1300, 1000, 900] })];
        Assert.All(Crowd.Scores(days, Mode.Rule), s => Assert.Equal(0, s, 12));
    }

    [Fact]
    public void The_dearest_third_is_sold_and_the_cheapest_bought()
    {
        Closes[] days = Flat(6);
        days[^1].Seoul[2] = 1100;
        days[^1].Seoul[5] = 1200;
        days[^1].Seoul[1] = 900;
        days[^1].Seoul[3] = 800;
        Assert.Equal([0.25m, -0.25m, 0.25m, 0m, -0.25m, 0m], Crowd.Shares(days, Mode.Rule));
        Assert.Equal([-0.25m, 0.25m, -0.25m, 0m, 0.25m, 0m], Crowd.Shares(days, Mode.Follow));
    }

    [Fact]
    public void The_price_control_does_not_look_at_Seoul()
    {
        Closes[] days = Market.Wander(6, Crowd.Usual, 2);
        Closes[] other = [.. days.Select(d => d with { Seoul = [.. d.Seoul.Reverse()] })];
        Assert.Equal(Crowd.Shares(days, Mode.Price), Crowd.Shares(other, Mode.Price));
        Assert.NotEqual(Crowd.Shares(days, Mode.Rule), Crowd.Shares(other, Mode.Rule));
    }

    [Theory]
    [InlineData(Mode.Rule)]
    [InlineData(Mode.Follow)]
    [InlineData(Mode.Price)]
    public void As_many_dollars_are_short_as_long(Mode mode)
    {
        for (int seed = 0; seed < 50; seed++)
        {
            decimal[] shares = Crowd.Shares(Market.Wander(12, Crowd.Usual, seed), mode);
            Assert.Equal(0m, shares.Sum());
            Assert.Equal(1m, shares.Sum(Math.Abs));
        }
    }

    [Fact]
    public void Less_than_sixty_days_is_refused() => Assert.Throws<ArgumentOutOfRangeException>(() => Crowd.Shares(Flat(3, 59), Mode.Rule));
}
