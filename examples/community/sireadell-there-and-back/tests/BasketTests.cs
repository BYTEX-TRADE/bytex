namespace Sireadell.ThereAndBack.Tests;

/// <summary>The rule and its proof, without an exchange.</summary>
public sealed class BasketTests
{
    private static Basket Open(int coins, Split split = Split.SquareRoot, decimal balance = 4_000m, decimal cost = 0m)
    {
        Basket basket = new(coins, balance, split, cost);
        Array.Fill(basket.Price, 100m);
        Trade(basket);
        return basket;
    }

    /// <summary>Goes back to the shares at the prices of the moment, in amounts of any size.</summary>
    private static void Trade(Basket basket)
    {
        (decimal[] change, _) = basket.Plan(new bool[basket.Coins], (_, amount) => amount, 0m);
        for (int i = 0; i < basket.Coins; i++)
        {
            basket.Fill(i, change[i], basket.Price[i], 0m);
        }

        basket.Settle([.. basket.Price]);
    }

    [Fact]
    public void The_worked_example_of_the_readme()
    {
        // 4,000 USDT: 2,000 stay dollars, 1,000 go into each of two coins at 100.
        Basket basket = Open(2);
        Assert.Equal((2_000m, 10m, 10m), (basket.Cash, basket.Held[0], basket.Held[1]));

        // The first coin goes to 400. The account is 2,000 + 4,000 + 1,000; the floor 4,000 x (2 + 1) / 2.
        basket.Price[0] = 400m;
        Assert.Equal((7_000m, 6_000m), (basket.Value, basket.Floor));
        Assert.Equal(7m / 6m, basket.Harvest(), 20);

        // Back to half dollars. The coins share 3,500 as 2 to 1, the roots of 4 and 1.
        Trade(basket);
        Assert.Equal(3_500m, basket.Cash, 20);
        Assert.Equal(3_500m * 2m / 3m, basket.Held[0] * 400m, 20);
        Assert.Equal(3_500m / 3m, basket.Held[1] * 100m, 20);
        Assert.Equal(1m, basket.Harvest(), 20);

        // And back to 100. Every price is where it began, the untouched basket is back at 4,000, this one is not.
        basket.Price[0] = 100m;
        Assert.Equal((5_250m, 4_000m), (decimal.Round(basket.Value, 15), basket.Floor));
        Assert.Equal(5_250m / 4_000m / (7m / 6m), basket.Harvest(), 20);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(10)]
    public void No_prices_can_make_the_harvest_negative(int coins)
    {
        Random random = new(coins);
        for (int run = 0; run < 300; run++)
        {
            Basket basket = Open(coins);
            decimal banked = 1m;
            for (int step = 0; step < 40; step++)
            {
                // Anything from a millionth to a million times the price, and often nothing at all.
                double size = Math.Pow(10, (random.NextDouble() * 6) - 5);
                for (int i = 0; i < coins; i++)
                {
                    double move = random.NextDouble() < 0.3 ? 0 : (random.NextDouble() - 0.5) * size;
                    basket.Price[i] = Math.Clamp(basket.Price[i] * (decimal)Math.Pow(10, move), 0.0001m, 100_000_000m);
                }

                decimal harvest = basket.Harvest();
                Assert.True(harvest >= 1m - 1e-18m, $"{harvest}");
                Assert.True(basket.Value >= (basket.Floor * banked) - 1e-10m);
                if (random.NextDouble() < 0.5)
                {
                    banked *= harvest;
                    Trade(basket);
                    Assert.Equal(1.0, (double)(basket.Value / (basket.Floor * banked)), 12);
                }
            }
        }
    }

    [Fact]
    public void Shares_that_are_not_those_of_the_roots_lose_the_promise()
    {
        // Equal coins against the floor of the square root: the first coin goes up 9 times, is cut to an equal share, and
        // comes back. The proof needs its own shares.
        Basket right = Open(2);
        Basket equal = Open(2, Split.Equal);
        foreach (Basket basket in new[] { right, equal })
        {
            basket.Price[0] = 10_000m;
            Trade(basket);
        }

        decimal before = equal.Value / equal.Floor;
        (right.Price[0], equal.Price[0]) = (20_000m, 20_000m);
        Assert.True(right.Harvest() > 1m);
        Assert.True(equal.Value / equal.Floor < before);
    }

    [Theory]
    [InlineData(Split.SquareRoot)]
    [InlineData(Split.Equal)]
    [InlineData(Split.Drift)]
    public void Each_split_never_falls_behind_its_own_floor(Split split)
    {
        Random random = new(5);
        for (int run = 0; run < 100; run++)
        {
            Basket basket = Open(4, split);
            for (int step = 0; step < 20; step++)
            {
                for (int i = 0; i < 4; i++)
                {
                    basket.Price[i] *= (decimal)Math.Exp((random.NextDouble() - 0.5) * 1.5);
                }

                Assert.True(basket.Harvest() >= 1m - 1e-15m);
                Trade(basket);
            }
        }
    }

    [Fact]
    public void A_dying_coin_costs_the_floor_its_tenth_and_no_more()
    {
        // The first of ten coins halves thirty times, and the account goes back to its shares each time.
        Basket root = Open(10);
        Basket equal = Open(10, Split.Equal);
        for (int i = 0; i < 30; i++)
        {
            foreach (Basket basket in new[] { root, equal })
            {
                basket.Price[0] /= 2m;
                Trade(basket);
            }
        }

        Assert.Equal(0.9, (double)(root.Floor / 4_000m), 4);
        Assert.True(root.Value > 0.9m * 4_000m);
        Assert.InRange(equal.Value / 4_000m, 0.35m, 0.6m);   // it bought the falling coin thirty times
    }

    [Fact]
    public void The_cost_of_the_trade_is_taken_from_both_halves()
    {
        Basket basket = new(2, 4_000m, Split.SquareRoot, 0.01m);
        Array.Fill(basket.Price, 100m);
        (decimal[] change, decimal cost) = basket.Plan([false, false], (_, amount) => amount, 0m);
        Assert.Equal(19.9m, change[0]  + change[1]);   // half of 4,000 less a cost of 20
        Assert.Equal(19.9m / 4_000m, cost);
    }

    [Fact]
    public void Small_orders_and_gone_coins_are_left_out()
    {
        // At 100, 100 and 400 the shares of the coins are 1, 1 and 2 of 4, and half of the account is 4,000. (3,000 dollars
        // and three times 10 coins.) The first two are due 1,000 each and have it, the third is due 2,000 and has 4,000.
        Basket basket = Open(3, balance: 6_000m);
        basket.Price[2] = 400m;
        decimal Cents(int coin, decimal amount) => Math.Floor(amount * 100m) / 100m;
        Assert.Equal([1.25m, 1.25m, -4.37m], basket.Plan([false, false, false], Cents, 0m).Change);
        Assert.Equal([0m, 0m, -4.37m], basket.Plan([false, false, false], Cents, 126m).Change);
        Assert.Equal([1.25m, 1.25m, 0m], basket.Plan([false, false, true], Cents, 0m).Change);
    }

    [Theory]
    [InlineData(4, 2, 2)]
    [InlineData(0.0001, 2, 0.01)]
    [InlineData(1048576, 20, 2)]
    [InlineData(1, 7, 1)]
    public void Roots_are_right_to_the_last_digits(double value, int degree, double root)
    {
        Assert.Equal((decimal)root, Basket.Root((decimal)value, degree), 24);
        Assert.Equal((decimal)root, Tool.Replica.Root((decimal)value, degree), 24);
    }

    [Fact]
    public void A_saved_basket_goes_on_as_if_it_had_not_stopped()
    {
        Basket basket = Open(3);
        basket.Price[1] = 170m;
        Trade(basket);
        basket.Price[2] = 60m;
        Basket next = new(3, 1m, Split.SquareRoot, 0m);
        next.Load(basket.Save());
        Assert.Equal((basket.Harvest(), basket.Floor, basket.Value), (next.Harvest(), next.Floor, next.Value));
        Assert.Equal(basket.Save(), next.Save());
    }
}
