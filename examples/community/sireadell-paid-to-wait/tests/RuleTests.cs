namespace Sireadell.PaidToWait.Tests;

/// <summary>The arithmetic, by hand and on prices no market has seen.</summary>
public sealed class RuleTests
{
    [Fact]
    public void The_worked_example_of_the_readme()
    {
        // 1 bitcoin, sold for 40,000 dollars in 400 contracts of 100 dollars.
        ShortBook book = new(100m);
        book.Sell(400m, 40_000m);
        Assert.Equal((40_000m, 1m), (book.Dollars, book.SoldFor));

        // The future halves: the contracts now cost 2 coins and were sold for 1. The account has 2 coins of 20,000.
        Assert.Equal(1m, book.Open(20_000m));
        Assert.Equal(40_000m, (1m + book.Open(20_000m)) * 20_000m);

        // It doubles: the short has lost half a coin. The account has half a coin of 80,000.
        Assert.Equal(-0.5m, book.Open(80_000m));
        Assert.Equal(40_000m, (1m + book.Open(80_000m)) * 80_000m);
    }

    [Fact]
    public void Coins_plus_the_short_are_the_same_dollars_at_any_price()
    {
        Random random = new(5);
        for (int run = 0; run < 2_000; run++)
        {
            decimal sold = Math.Round((decimal)(Math.Pow(10, random.NextDouble() * 6) / 10), 2) + 0.01m;
            decimal contracts = random.Next(1, 100_000);
            ShortBook book = new(10m);
            book.Sell(contracts, sold);
            decimal coins = book.Dollars / sold;
            foreach (decimal times in new[] { 0.0001m, 0.01m, 0.5m, 1m, 3m, 100m, 10_000m })
            {
                decimal price = sold * times;
                decimal account = coins + book.Open(price);
                Assert.Equal(1m, account * price / book.Dollars, 12);

                // The exchange wants 2.5 % of the contracts' value in coins. The account always has 100 % of it, so it is never closed by force.
                Assert.True(account > 0.025m * book.Dollars / price);
            }
        }
    }

    [Fact]
    public void Contracts_sold_in_parts_and_bought_back_in_parts_keep_their_average()
    {
        ShortBook book = new(100m);
        book.Sell(100m, 20_000m);
        book.Sell(300m, 30_000m);
        Assert.Equal((400m, 1.5m), (book.Contracts, book.SoldFor));
        book.BuyBack(100m);
        Assert.Equal((300m, 1.125m), (book.Contracts, book.SoldFor));
        book.BuyBack(300m);
        Assert.Equal((0m, 0m), (book.Contracts, book.SoldFor));
        Assert.Equal(0m, book.Open(1m));
    }

    [Theory]
    [InlineData(0, 1.0, 399)]      // 40,000 less 0.1 % is 39,960
    [InlineData(399, 1.0, 0)]      // hedged
    [InlineData(200, 1.0, 199)]    // half filled: the rest is sent again
    [InlineData(399, 1.001, 0)]    // 0.1 % more coins: not worth a fee
    [InlineData(399, 1.01, 4)]     // 1 % more: 403 contracts
    [InlineData(400, 1.0, 0)]      // never above the coins, but not cut for nothing either
    [InlineData(410, 1.0, -11)]    // too many: down to 399
    [InlineData(0, 0.002, 0)]      // less than one contract
    [InlineData(5, 0.0, -5)]
    public void The_size_of_the_sale(int contracts, double coins, int change)
    {
        ShortBook book = new(100m);
        book.Load(contracts, contracts * 100m / 40_000m);
        Assert.Equal(change, book.Change((decimal)coins, 40_000m, 0.001m, 0.0025m));
    }

    [Fact]
    public void The_trend_is_up_while_the_close_is_above_the_average_with_itself_in_it()
    {
        TrendRule trend = new(3);
        trend.Add(10m);
        trend.Add(11m);
        Assert.Null(trend.In);
        trend.Add(12m);                 // average 11
        Assert.True(trend.In);
        trend.Add(11m);                 // average 11.33
        Assert.False(trend.In);
        trend.Add(11.5m);               // average 11.5, and equal is not above
        Assert.False(trend.In);
        trend.Add(11.6m);
        Assert.True(trend.In);
    }

    [Fact]
    public void A_late_trend_gives_old_answers_and_survives_saving()
    {
        TrendRule now = new(3);
        TrendRule late = new(3, 2);
        List<bool?> answers = [];
        Random random = new(1);
        for (int day = 0; day < 60; day++)
        {
            decimal close = random.Next(90, 110);
            now.Add(close);
            late.Add(close);
            answers.Add(now.In);
            Assert.Equal(day < 4 ? null : answers[day - 2], late.In);
            TrendRule copy = new(3, 2);
            copy.Load(late.Save());
            Assert.Equal(late.Save(), copy.Save());
            late = copy;
        }
    }
}
