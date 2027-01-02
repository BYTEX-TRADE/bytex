using System.Globalization;

namespace Sireadell.ThreeTimesHindsight.Tool;

/// <summary>Pass marks 1 to 5: the cost of the switching rule against hindsight, its controls and chance.</summary>
internal static class Promise
{
    private const int Draws = 1000;
    private const int Seed = 20260101;

    private static readonly SwitchRule[] Controls = [SwitchRule.Forecast, SwitchRule.AlwaysOn, SwitchRule.Sign];

    public static int Run(Dictionary<string, string> options)
    {
        string catalog = Program.Need(options, "catalog");
        decimal fee = decimal.Parse(options.GetValueOrDefault("fee", "0.0015"), NumberStyles.Float, CultureInfo.InvariantCulture);
        Dictionary<string, (long[] Times, decimal[] Rates)> history = Program.CoinList(options).ToDictionary(c => c, c => Ledger.Read(catalog, c));
        Ledger[] Rule(SwitchRule rule, decimal scale = 1m) => [.. history.Select(h => Ledger.Of(h.Key, h.Value.Times, h.Value.Rates, rule, fee, scale))];

        Ledger[] bucket = Rule(SwitchRule.Bucket);
        Dictionary<SwitchRule, Ledger[]> controls = Controls.ToDictionary(c => c, c => Rule(c));
        Print($"Cost of deciding, in % of the position over the whole period. Fee of one switch {100m * fee:0.00} %.");
        Print($"coin   payments  best possible  bucket  times best  switches  spill  forecast  always on    sign");
        for (int i = 0; i < bucket.Length; i++)
        {
            Ledger b = bucket[i];
            Print($"{b.Code,-5}  {b.Rates.Count,8}  {100m * b.Best,13:0.00}  {100m * b.Cost,6:0.00}  {b.Ratio,10:0.00}  {b.Switches,8}  {100m * b.Spill,5:0.00}  {100m * controls[SwitchRule.Forecast][i].Cost,8:0.00}  {100m * controls[SwitchRule.AlwaysOn][i].Cost,9:0.00}  {100m * controls[SwitchRule.Sign][i].Cost,6:0.00}");
        }

        decimal best = bucket.Sum(b => b.Best);
        decimal cost = bucket.Sum(b => b.Cost);
        Print($"all    {bucket.Sum(b => b.Rates.Count),8}  {100m * best,13:0.00}  {100m * cost,6:0.00}  {cost / best,10:0.00}  {bucket.Sum(b => b.Switches),8}  {100m * bucket.Sum(b => b.Spill),5:0.00}  {100m * controls[SwitchRule.Forecast].Sum(c => c.Cost),8:0.00}  {100m * controls[SwitchRule.AlwaysOn].Sum(c => c.Cost),9:0.00}  {100m * controls[SwitchRule.Sign].Sum(c => c.Cost),6:0.00}");
        Print($"worst coin, times best: bucket {Worst(bucket):0.00}, forecast {Worst(controls[SwitchRule.Forecast]):0.00}, always on {Worst(controls[SwitchRule.AlwaysOn]):0.00}, sign {Worst(controls[SwitchRule.Sign]):0.00}");
        foreach (decimal scale in new[] { 0.5m, 2m })
        {
            Ledger[] other = Rule(SwitchRule.Bucket, scale);
            Print($"bucket of {scale:0.0} round trips, for information only: cost {100m * other.Sum(c => c.Cost):0.00} %, worst coin {Worst(other):0.00} times best");
        }

        // The rule's own schedule, moved in time by the same random number of payments for every coin.
        Random random = new(Seed);
        int shortest = bucket.Min(b => b.Rates.Count);
        int beaten = 0;
        decimal sum = 0m;
        decimal[] costs = new decimal[Draws];
        for (int draw = 0; draw < Draws; draw++)
        {
            int shift = random.Next(1, shortest);
            costs[draw] = bucket.Sum(b => Hindsight.Cost(b.Rates, b.On, fee, shift));
            sum += costs[draw];
            beaten += cost < costs[draw] ? 1 : 0;
        }

        Print($"placebo: {Draws} random shifts cost {100m * sum / Draws:0.00} % on average and {100m * costs.Min():0.00} % at best; the rule is cheaper than {beaten} of them");

        int broken = bucket.Sum(b => b.Broken);
        bool enough = bucket.Sum(b => b.Switches) >= 20;
        bool[] marks =
        [
            Mark("1", broken == 0, true, $"cost at most 3 times the best schedule plus the spill, after every payment of every coin ({broken} failures)"),
            Mark("2", cost <= 2m * best, enough, "cost of all coins together at most 2 times the best schedule"),
            Mark("3", Controls.All(c => Worst(bucket) < Worst(controls[c])), enough, "worst coin closer to the best schedule than the worst coin of each control"),
            Mark("4", beaten >= 950, enough, "cheaper than at least 950 of 1000 random shifts of its own schedule"),
        ];
        Mark("7", Controls.All(c => cost < controls[c].Sum(l => l.Cost)), enough, "extra, not needed: cheaper than every control on all coins together");
        return marks.All(m => m) ? 0 : 1;
    }

    private static decimal Worst(IEnumerable<Ledger> rows) => rows.Max(r => r.Ratio);

    private static bool Mark(string number, bool passed, bool decided, string text)
    {
        Console.WriteLine($"{(!decided ? "UNDECIDED (under 20 switches)" : passed ? "PASS" : "FAIL")} mark {number}: {text}");
        return passed && decided;
    }

    private static void Print(FormattableString line) => Console.WriteLine(FormattableString.Invariant(line));
}
