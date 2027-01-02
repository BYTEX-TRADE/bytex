namespace Sireadell.MarriageRule.Tests;

public sealed class RuleTests
{
    // Rounds start on the first day of the made-up market with this seed.
    private static readonly int Seed = Market.First.DayNumber % 90;

    /// <summary>The first day, counted from 0, on which the coin is held, and the first after it on which it is not.</summary>
    private static (int Bought, int Sold) Days(Mode mode, Func<int, double> price)
    {
        Rule rule = new(mode, Seed);
        bool[] held = [.. Enumerable.Range(1, 90).Select(days => rule.Held(Market.Of([.. Enumerable.Range(0, days).Select(price)]), 0)[0])];
        int bought = Array.IndexOf(held, true);
        return (bought, Array.IndexOf(held, false, Math.Max(0, bought)));
    }

    [Fact]
    public void It_takes_the_first_price_better_than_all_it_watched()
    {
        // The low of the first 17 days is 95. Day 20 equals it and day 25 beats it. Later lows are missed.
        // The high of days 45 to 61 is 120. Day 70 beats it.
        double Price(int d) => d switch { 5 => 95, 20 => 95, 25 => 94, 40 => 50, 50 => 120, 70 => 121, 80 => 300, _ => 100 };
        Assert.Equal((25, 70), Days(Mode.Rule, Price));
    }

    [Fact]
    public void Without_a_better_price_it_takes_the_last_day() => Assert.Equal((44, 89), Days(Mode.Rule, d => 100));

    [Fact]
    public void A_price_in_the_watching_days_is_never_taken() => Assert.Equal((44, 89), Days(Mode.Rule, d => d is 3 ? 10 : d is 48 ? 900 : 100));

    [Fact]
    public void The_controls_take_the_first_and_the_last_day()
    {
        Assert.Equal((0, 45), Days(Mode.Eager, d => 100 + d));
        Assert.Equal((44, 89), Days(Mode.Late, d => 100 + d));
    }

    [Fact]
    public void On_random_orders_it_finds_the_very_best_day_about_37_times_in_100()
    {
        Random random = new(2);
        int best = 0;
        for (int i = 0; i < 1500; i++)
        {
            double[] price = [.. Enumerable.Range(0, 90).Select(_ => 100 + random.NextDouble())];
            best += price[Days(Mode.Rule, d => price[d]).Bought] == price[..45].Min() ? 1 : 0;
        }

        Assert.InRange(best / 1500.0, 0.33, 0.42);
    }
}
