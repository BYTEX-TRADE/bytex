using Sireadell.ThreeTimesHindsight.Tool;

namespace Sireadell.ThreeTimesHindsight.Tests;

public sealed class SwitchBookTests
{
    private const decimal Fee = 0.0015m;
    private const long Step = 8L * 3_600_000_000_000L;

    private static Ledger Run(IReadOnlyList<decimal> rates, SwitchRule rule = SwitchRule.Bucket, decimal scale = 1m) =>
        Ledger.Of("BTC", [.. rates.Select((_, i) => (i + 1L) * Step)], rates, rule, Fee, scale);

    [Fact]
    public void The_worked_example_of_the_readme()
    {
        // In hundredths of a percent. The bucket starts empty at -15 and is full at +15.
        SwitchBook book = new(SwitchRule.Bucket, Fee);
        (decimal Rate, decimal Level, bool On, decimal Cost, decimal Spill)[] rows =
        [
            (10m, -5m, false, 10m, 0m),
            (10m, 5m, false, 20m, 0m),
            (-4m, 1m, false, 20m, 0m),
            (16m, 15m, true, 51m, 2m),     // missed 16, paid 15 to switch on, 2 did not fit
            (5m, 15m, true, 51m, 2m),
            (-20m, -5m, true, 71m, 2m),
            (-10m, -15m, false, 96m, 2m),  // paid 10, and 15 to switch off
            (3m, -12m, false, 99m, 2m),
        ];
        long at = 0;
        foreach ((decimal rate, decimal level, bool on, decimal cost, decimal spill) in rows)
        {
            book.Add(at += Step, rate / 10_000m);
            Assert.Equal((level / 10_000m, on, cost / 10_000m, spill / 10_000m), (book.Level, book.On, book.Cost, book.Spill));
        }

        Assert.Equal(2, book.Switches);

        // On at once, off after the fifth payment: 15 + 4 + 15 + 3. No schedule is cheaper.
        Assert.Equal(0.0037m, Hindsight.Best([.. rows.Select(r => r.Rate / 10_000m)], Fee)[^1]);
    }

    [Fact]
    public void Ten_thousand_made_up_histories_never_break_the_promise()
    {
        Random random = new(7);
        for (int run = 0; run < 10_000; run++)
        {
            double size = Math.Pow(10, (random.NextDouble() * 3) - 5);
            double lean = 0;
            decimal[] rates = new decimal[random.Next(1, 120)];
            for (int i = 0; i < rates.Length; i++)
            {
                lean = random.NextDouble() < 0.1 ? (random.NextDouble() - 0.5) * 2 : lean;
                rates[i] = Math.Round((decimal)(size * (lean + random.NextDouble() - 0.5)), 8);
            }

            Assert.Equal(0, Run(rates).Broken);
        }
    }

    [Fact]
    public void An_enemy_who_knows_the_rule_gets_close_to_three_and_no_further()
    {
        // Small payments against the rule's current state, for ever.
        SwitchBook book = new(SwitchRule.Bucket, Fee);
        List<decimal> rates = [];
        for (int i = 0; i < 60_000; i++)
        {
            decimal rate = book.On ? -0.00001m : 0.00001m;
            rates.Add(rate);
            book.Add(i * Step, rate);
        }

        Ledger ledger = Run(rates);
        Assert.Equal(0, ledger.Broken);
        Assert.InRange(ledger.Ratio, 2.95m, 3m);
    }

    [Fact]
    public void The_same_enemy_can_ruin_a_rule_without_the_promise()
    {
        // Always on, against payments that are always asked of it.
        Ledger ledger = Run([.. Enumerable.Repeat(-0.0001m, 5_000)], SwitchRule.AlwaysOn);
        Assert.Equal(0m, ledger.Best);
        Assert.True(ledger.Cost > 0.5m);
        Assert.True(ledger.Broken > 4_900);
    }

    [Fact]
    public void Hindsight_equals_the_best_of_every_schedule_there_is()
    {
        Random random = new(3);
        for (int run = 0; run < 40; run++)
        {
            decimal[] rates = [.. Enumerable.Range(0, 10).Select(_ => Math.Round((decimal)((random.NextDouble() - 0.5) * 0.006), 6))];
            decimal best = decimal.MaxValue;
            for (int mask = 0; mask < 1 << rates.Length; mask++)
            {
                best = Math.Min(best, Hindsight.Cost(rates, [.. rates.Select((_, i) => (mask >> i & 1) == 1)], Fee));
            }

            Assert.Equal(best, Hindsight.Best(rates, Fee)[^1]);
        }
    }

    [Theory]
    [InlineData(SwitchRule.Bucket)]
    [InlineData(SwitchRule.Forecast)]
    [InlineData(SwitchRule.AlwaysOn)]
    [InlineData(SwitchRule.Sign)]
    public void The_books_cost_is_the_cost_of_its_schedule(SwitchRule rule)
    {
        Random random = new(11);
        decimal[] rates = [.. Enumerable.Range(0, 900).Select(i => Math.Round((decimal)((Math.Sin(i / 60.0) * 0.0004) + ((random.NextDouble() - 0.5) * 0.0004)), 8))];
        Ledger ledger = Run(rates, rule);

        // A switch made by the last payment is in the book already but meets no payment.
        SwitchBook book = new(rule, Fee);
        for (int i = 0; i < rates.Length; i++)
        {
            book.Add((i + 1) * Step, rates[i]);
        }

        decimal late = book.On == ledger.On[^1] ? 0m : Fee;
        Assert.Equal(Hindsight.Cost(rates, ledger.On, Fee) + late, ledger.Cost);
        Assert.True(ledger.Switches > 0);
    }

    [Fact]
    public void Forecast_waits_for_28_days_and_then_asks_for_a_round_trip()
    {
        // 0.004 % three times a day is 0.34 % in 28 days, above the 0.30 % of a round trip.
        SwitchBook book = new(SwitchRule.Forecast, Fee);
        int first = Enumerable.Range(0, 200).First(i => book.Add(i * Step, 0.00004m));
        Assert.Equal(84, first);

        SwitchBook poor = new(SwitchRule.Forecast, Fee);
        Assert.DoesNotContain(Enumerable.Range(0, 200), i => poor.Add(i * Step, 0.00003m));
    }

    [Theory]
    [InlineData(SwitchRule.Bucket)]
    [InlineData(SwitchRule.Forecast)]
    public void A_saved_book_goes_on_as_if_it_had_not_stopped(SwitchRule rule)
    {
        Random random = new(5);
        SwitchBook whole = new(rule, Fee);
        SwitchBook parts = new(rule, Fee);
        for (int i = 0; i < 2_000; i++)
        {
            decimal rate = Math.Round((decimal)((Math.Sin(i / 90.0) * 0.0004) + ((random.NextDouble() - 0.5) * 0.0004)), 8);
            whole.Add(i * Step, rate);
            parts.Add(i * Step, rate);
            if (i % 37 == 0)
            {
                SwitchBook next = new(rule, Fee);
                next.Load(parts.Save());
                parts = next;
            }

            Assert.Equal(whole.Save(), parts.Save());
        }

        Assert.True(whole.Switches > 2);
    }
}
