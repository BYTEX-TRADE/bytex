namespace Sireadell.TwoMoods.Tests;

public sealed class RuleTests
{
    /// <summary>A made-up market that is calm, then wild, then calm again, in blocks of 50 days.</summary>
    private static double[] Blocks(int seed, double calm = 0.01, double wild = 0.05, int shift = 0)
    {
        Random random = new(seed);
        double Normal() => Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
        return [.. Enumerable.Range(0, Rule.Window).Select(i => Normal() * (((i / 50) + shift) % 2 == 0 ? calm : wild))];
    }

    private static History ToMarket(double[] changes)
    {
        double price = 100;
        return Market.Of([price, .. changes.Select(c => price *= 1 + c)]);
    }

    [Fact]
    public void It_learns_how_wild_each_mood_is_and_that_moods_last()
    {
        Moods moods = Rule.Learn(Blocks(1));
        Assert.InRange(Math.Sqrt(moods.CalmVariance), 0.008, 0.012);
        Assert.InRange(Math.Sqrt(moods.WildVariance), 0.042, 0.058);
        Assert.True(moods.CalmStays > 0.9);
        Assert.True(moods.WildStays > 0.9);
    }

    [Fact]
    public void It_knows_the_mood_of_the_last_day()
    {
        double[] endsWild = Blocks(2);
        double[] endsCalm = Blocks(2, shift: 1);
        Assert.True(Rule.CalmToday(endsWild, Rule.Learn(endsWild)) < 0.1);
        Assert.True(Rule.CalmToday(endsCalm, Rule.Learn(endsCalm)) > 0.9);
    }

    [Fact]
    public void Learning_never_makes_the_changes_less_likely_than_one_mood_does()
    {
        // The chance of all changes under the learned moods, against one normal spread for all days.
        double[] x = Blocks(3);
        Moods m = Rule.Learn(x);
        double mean = x.Average();
        double variance = x.Average(v => (v - mean) * (v - mean));
        double Log(double v, double a, double b) => (-(v - a) * (v - a) / (2 * b)) - (0.5 * Math.Log(2 * Math.PI * b));
        double one = x.Sum(v => Log(v, mean, variance));
        double two = 0;
        double calm = 0.5;
        for (int t = 0; t < x.Length; t++)
        {
            double prior = t == 0 ? calm : (calm * m.CalmStays) + ((1 - calm) * (1 - m.WildStays));
            double a = prior * Math.Exp(Log(x[t], m.CalmMean, m.CalmVariance));
            double b = (1 - prior) * Math.Exp(Log(x[t], m.WildMean, m.WildVariance));
            two += Math.Log(a + b);
            calm = a / (a + b);
        }

        Assert.True(two > one + 50);
    }

    [Fact]
    public void The_modes_do_what_they_say()
    {
        History wild = ToMarket(Blocks(4));
        History calm = ToMarket(Blocks(4, shift: 1));
        Assert.Equal([0], new Rule(Mode.Rule, 1).Shares(wild));
        Assert.Equal([1], new Rule(Mode.Rule, 1).Shares(calm));
        Assert.Equal([1], new Rule(Mode.Opposite, 1).Shares(wild));
        Assert.Equal([0], new Rule(Mode.Plain, 1).Shares(wild));
        Assert.Equal([1], new Rule(Mode.Plain, 1).Shares(calm));
        Assert.Equal([1], new Rule(Mode.Everything, 1).Shares(wild));
    }

    [Fact]
    public void A_flat_market_and_one_huge_day_do_not_break_it()
    {
        double[] flat = new double[Rule.Window];
        Assert.InRange(Rule.CalmToday(flat, Rule.Learn(flat)), 0, 1);
        double[] shock = Blocks(5);
        shock[^1] = -0.9;
        Assert.InRange(Rule.CalmToday(shock, Rule.Learn(shock)), 0, 0.01);
    }
}
