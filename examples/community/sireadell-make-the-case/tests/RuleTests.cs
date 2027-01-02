namespace Sireadell.MakeTheCase.Tests;

public sealed class RuleTests
{
    [Fact]
    public void A_verdict_falls_when_one_side_is_nine_times_as_likely()
    {
        Assert.Equal(0, Rule.Verdict([1, 1, 0.19], clock: false));
        Assert.Equal(1, Rule.Verdict([1, 1, 0.20], clock: false));
        Assert.Equal(-1, Rule.Verdict([-1, 0.5, -1.7], clock: false));
    }

    [Fact]
    public void A_new_trial_starts_from_zero_and_the_old_verdict_stands_until_it_ends()
    {
        Assert.Equal(1, Rule.Verdict([3, -2], clock: false));
        Assert.Equal(-1, Rule.Verdict([3, -2, -0.2], clock: false));
    }

    [Fact]
    public void The_clock_waits_for_its_day_whatever_the_evidence()
    {
        double[] strong = [.. Enumerable.Repeat(5.0, Rule.Fixed - 1)];
        Assert.Equal(0, Rule.Verdict(strong, clock: true));
        Assert.Equal(1, Rule.Verdict([.. strong, 5.0], clock: true));
    }

    [Fact]
    public void Evidence_by_hand()
    {
        // 60 days of 1 % either way, then a rise of 2 %: 2 * 0.1 * 0.02 / 0.01 = 0.4.
        double price = 100;
        List<double> closes = [price];
        for (int i = 0; i < Rule.Usual; i++)
        {
            closes.Add(price *= i % 2 == 0 ? 1.01 : 0.99);
        }

        closes.Add(price * 1.02);
        Assert.Equal(0.4, Assert.Single(Rule.Evidence(Market.Of([.. closes]), 0)), 9);
    }

    [Fact]
    public void With_a_true_drift_it_errs_about_one_time_in_ten_and_without_one_it_needs_about_121_days()
    {
        Random random = new(3);
        double Normal() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
        int wrong = 0;
        double days = 0;
        const int Trials = 4000;
        for (int i = 0; i < Trials; i++)
        {
            double sum = 0;
            while (Math.Abs(sum) < Rule.Enough)
            {
                sum += 2 * Rule.Drift * (Rule.Drift + Normal());
            }

            wrong += sum < 0 ? 1 : 0;
            for (sum = 0; Math.Abs(sum) < Rule.Enough; days++)
            {
                sum += 2 * Rule.Drift * Normal();
            }
        }

        // It steps a little past the line, so it errs a bit less and takes a bit longer than the formulas say.
        Assert.InRange((double)wrong / Trials, 0.07, 0.11);
        Assert.InRange(days / Trials, Rule.Fixed, Rule.Fixed + 20);
    }

    [Fact]
    public void A_coin_that_keeps_rising_is_held_and_the_against_control_takes_the_one_that_falls()
    {
        double[] Path(double drift) => [.. Enumerable.Range(0, 200).Select(d => 100 * Math.Exp((drift * d) + (0.01 * (d % 2))))];
        History history = Market.Of(Path(0.004), Path(-0.004));
        Assert.Equal([0.5, 0], new Rule(Mode.Rule, 1).Shares(history));
        Assert.Equal([0, 0.5], new Rule(Mode.Against, 1).Shares(history));
    }
}
