namespace Sireadell.Underwater.Tests;

public sealed class RuleTests
{
    /// <summary>A coin at 100 for 300 days, then some days at 200. Coins traded per day are given for both stretches.</summary>
    private static History Step(double before, double after, int days)
    {
        History history = new(1);
        for (int d = 0; d < 300 + days; d++)
        {
            double price = d < 300 ? 100 : 200;
            history.Add(Market.First.AddDays(d), [new Candle(price, price, price, price, price * (d < 300 ? before : after))]);
        }

        return history;
    }

    [Fact]
    public void One_usual_day_moves_the_average_by_one_hundredth() => Assert.Equal(101.0, Rule.Paid(Step(10, 10, 1), 0), 9);

    [Fact]
    public void A_day_with_many_coins_moves_it_more()
    {
        // 100 coins on the last day, 990 on the 99 days before: 100 / 1090 of the holders are new.
        Assert.Equal(100 + (100 * 100 / 1090.0), Rule.Paid(Step(10, 100, 1), 0), 9);
        Assert.Equal(101.0, Rule.Paid(Step(10, 100, 1), 0, byVolume: false), 9);
    }

    [Fact]
    public void After_a_long_time_the_old_price_is_forgotten() => Assert.InRange(Rule.Paid(Step(10, 10, 900), 0), 199.9, 200);

    [Fact]
    public void A_crash_on_heavy_trading_leaves_few_people_under_water()
    {
        // The price falls from 200 to 100 and nearly all coins change hands there. Then it recovers to 130.
        History history = new(1);
        for (int d = 0; d < 320; d++)
        {
            double price = d < 300 ? 200 : d < 319 ? 100 : 130;
            history.Add(Market.First.AddDays(d), [new Candle(price, price, price, price, price * (d is >= 300 and < 319 ? 500 : 10))]);
        }

        Assert.Equal([1], new Rule(Mode.Rule, 1).Shares(history));
        Assert.Equal([0], new Rule(Mode.Clock, 1).Shares(history));
        Assert.Equal([0], new Rule(Mode.Losing, 1).Shares(history));
    }

    [Fact]
    public void The_average_stays_between_the_lowest_and_highest_price()
    {
        Candle[][] rows = Market.Wander(3, 400, 8);
        History history = Market.ToHistory(rows);
        Assert.All(Enumerable.Range(0, 3), c => Assert.InRange(Rule.Paid(history, c), rows.Min(r => r[c].Low), rows.Max(r => r[c].High)));
    }
}
