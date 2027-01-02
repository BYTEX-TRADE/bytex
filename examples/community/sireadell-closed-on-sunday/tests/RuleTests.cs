using Sireadell.ClosedOnSunday.Tool;

namespace Sireadell.ClosedOnSunday.Tests;

/// <summary>The rule and its arithmetic, without an exchange.</summary>
public sealed class RuleTests
{
    [Fact]
    public void Every_week_of_twenty_years_has_its_four_moments_at_the_same_hours_in_utc()
    {
        Dictionary<Moment, int> seen = [];
        DateTime from = new(2010, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (long hour = Tool.Markets.Of(from); hour < Tool.Markets.Of(from.AddYears(20)); hour++)
        {
            Moment moment = WeekendRule.At(hour);
            DateTime time = Tool.Markets.Time(hour);
            Moment wanted = (time.DayOfWeek, time.Hour) switch
            {
                (DayOfWeek.Friday, 21) => Moment.FridayPrice,
                (DayOfWeek.Sunday, 20) => Moment.SundayPrice,
                (DayOfWeek.Sunday, 21) => Moment.First,
                (DayOfWeek.Monday, 9) => Moment.Second,
                _ => Moment.None,
            };
            Assert.Equal(wanted, moment);
            seen[moment] = seen.GetValueOrDefault(moment) + 1;
        }

        Assert.All([Moment.SundayPrice, Moment.First, Moment.Second], m => Assert.InRange(seen[m], 1043, 1044));
    }

    [Theory]
    [InlineData("2024-03-10", -5, -4)]   // New York goes to summer time on this Sunday
    [InlineData("2024-11-03", -4, -5)]   // and back on this one
    public void The_first_purchase_is_never_later_than_the_return_of_the_home_market(string sunday, int before, int after)
    {
        // The currency week ends on Friday 17:00 and begins on Sunday 17:00 in New York.
        DateTime day = DateTime.SpecifyKind(DateTime.Parse(sunday, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);
        long friday = Tool.Markets.Of(day.AddDays(-2).AddHours(21)), first = Tool.Markets.Of(day.AddHours(21));
        Assert.Equal((Moment.FridayPrice, Moment.First), (WeekendRule.At(friday), WeekendRule.At(first)));
        long shuts = Tool.Markets.Of(day.AddDays(-2).AddHours(17 - before)), opens = Tool.Markets.Of(day.AddHours(17 - after));
        Assert.InRange(shuts - friday, 0, 1);
        Assert.InRange(opens - first, 0, 1);
        Assert.Equal(after == -4, Season.Summer(friday));
    }

    [Fact]
    public void A_shifted_week_keeps_its_length()
    {
        long friday = Run.At(Run.Friday);
        for (int days = 0; days < 7; days++)
        {
            Assert.Equal(Moment.FridayPrice, WeekendRule.At(friday + (24 * days), days));
            Assert.Equal(Moment.SundayPrice, WeekendRule.At(friday + (24 * days) + 47, days));
            Assert.Equal(Moment.First, WeekendRule.At(friday + (24 * days) + 49, days, 1));
            Assert.Equal(Moment.Second, WeekendRule.At(friday + (24 * days) + 61, days, 1));
        }
    }

    [Theory]
    [InlineData("1.25", "1.20", true)]
    [InlineData("1.25", "1.2499", true)]
    [InlineData("1.25", "1.25", false)]
    [InlineData("1.25", "1.30", false)]
    [InlineData(null, "1.20", false)]
    [InlineData("1.25", null, false)]
    public void Only_a_lower_price_buys_on_sunday(string? friday, string? sunday, bool first)
    {
        static decimal? Price(string? text) => text is null ? null : decimal.Parse(text, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(first, WeekendRule.BuysFirst(Pick.Rule, Price(friday), Price(sunday)));
        Assert.True(WeekendRule.BuysFirst(Pick.Sunday, Price(friday), Price(sunday)));
        Assert.False(WeekendRule.BuysFirst(Pick.Monday, Price(friday), Price(sunday)));
    }

    [Fact]
    public void The_example_of_the_readme()
    {
        // 100 dollars. Sunday 1.20, Monday 1.25: 83.33 or 80 coins. Half and half gives 81.67.
        Purchase sunday = new("EURUSDT", 0, true, 1.20m, 1.20m, 1.25m, 1.22m, 1.21m, 100m, 100m);
        Assert.Equal(204.08m, decimal.Round(sunday.AgainstSplit, 2));
        Assert.Equal((0m, 416.67m), (sunday.AgainstSunday, decimal.Round(sunday.AgainstMonday, 2)));
        Assert.Equal(-204.08m, decimal.Round((sunday with { Paid = 1.25m }).AgainstSplit, 2));
    }

    [Fact]
    public void The_fee_falls_out_whatever_the_prices_are()
    {
        // The proof of the README: D dollars with a fee f buy D / (1 + f) / price. Every term has the same 1 / (1 + f).
        Random random = new(5);
        decimal[] sizes = [0.000001m, 0.01m, 1m, 90_000m];
        for (int i = 0; i < 5_000; i++)
        {
            decimal sunday = sizes[random.Next(4)] * (decimal)(0.01 + random.NextDouble()), monday = sizes[random.Next(4)] * (decimal)(0.01 + random.NextDouble());
            decimal paid = random.Next(2) == 0 ? sunday : monday;
            decimal without = new Purchase("X", 0, true, paid, sunday, monday, null, null, 0m, 0m).AgainstSplit;
            foreach (decimal fee in new[] { 0m, 0.001m, 0.5m, 20m })
            {
                decimal money = 100m / (1m + fee);
                decimal gain = 10_000m * ((money / paid / ((money / 2m / sunday) + (money / 2m / monday))) - 1m);
                Assert.Equal((double)without, (double)gain, 9);
            }

            // And it is half the difference between the two prices, over their middle.
            decimal other = paid == sunday ? monday : sunday;
            Assert.Equal((double)(10_000m * (other - paid) / (other + paid)), (double)without, 9);
        }
    }

    [Theory]
    [InlineData(2018, 4, 1)]
    [InlineData(2019, 4, 21)]
    [InlineData(2024, 3, 31)]
    [InlineData(2025, 4, 20)]
    [InlineData(2026, 4, 5)]
    public void Easter_is_where_the_calendar_has_it(int year, int month, int day)
    {
        DateTime easter = new(year, month, day, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(easter, Season.Easter(year));
        Assert.True(Season.Holiday(Tool.Markets.Of(easter.AddDays(-2).AddHours(21))));
        Assert.False(Season.Holiday(Tool.Markets.Of(easter.AddDays(5).AddHours(21))));
    }
}
