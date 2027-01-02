namespace Sireadell.FastKnock.Tool;

/// <summary>Pass marks 2 to 7. Mark 1 is <see cref="Check"/>.</summary>
internal static class Marks
{
    private static readonly long Split = new DateTimeOffset(2023, 1, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds() * 1_000_000L;

    public static int Run(Dictionary<string, string> options)
    {
        Replay fast = Replay.Load(Program.Need(options, "fast"));
        Replay never = Replay.Load(Program.Need(options, "never"));
        Replay slow = Replay.Load(Program.Need(options, "slow"));
        List<(decimal Ratio, decimal Return, decimal Drawdown)> random = [];
        foreach (string path in Directory.GetFiles(Program.Need(options, "random"), "result.json", SearchOption.AllDirectories))
        {
            Replay run = Replay.Load(path);
            random.Add((run.Ratio, run.Return, run.Drawdown));
        }

        Row("fastKnock", fast);
        Row("neverPull", never);
        Row("pullSlow", slow);
        random.Sort((a, b) => a.Ratio.CompareTo(b.Ratio));
        if (random.Count > 0)
        {
            Program.Print($"pullRandom, {random.Count} runs: return / drawdown lowest {random[0].Ratio:0.000}, middle {random[random.Count / 2].Ratio:0.000}, highest {random[^1].Ratio:0.000}; middle return {100m * random.Select(r => r.Return).Order().ElementAt(random.Count / 2):0.00} %, middle drawdown {100m * random.Select(r => r.Drawdown).Order().ElementAt(random.Count / 2):0.00} %");
        }

        int filled = fast.Ladders.Count(l => l.Lots.Any(x => x.At != 0));
        int pulls = fast.Ladders.Count(l => l.FastAt is { } at && l.Lots.Any(x => x.At == 0 && x.Order.Status == "canceled" && x.Order.Last == at));
        Mark(2, filled >= 150 && pulls >= 50, $"{filled} ladders with a first fill (at least 150), {pulls} pulls (at least 50)");

        bool all = Compare("whole period", never, _ => true);
        Mark(3, all, $"lots the rule would have cancelled earn less than the other lots at steps 2 to 4");
        bool early = Compare("2020 to 2022", never, at => at < Split);
        bool late = Compare("2023 to 2026", never, at => at >= Split);
        Mark(4, early && late, $"the same in both halves");

        int beaten = random.Count(r => fast.Ratio > r.Ratio);
        Mark(5, fast.Ratio > never.Ratio && random.Count == 50 && beaten >= 45, $"return / drawdown {fast.Ratio:0.000} against {never.Ratio:0.000} without pulling, and above {beaten} of {random.Count} random runs (at least 45 of 50)");
        Mark(6, fast.Drawdown < never.Drawdown, $"max drawdown {100m * fast.Drawdown:0.00} % against {100m * never.Drawdown:0.00} %");
        decimal average = Average(fast.Lots.Where(l => l.Closed));
        Mark(7, average > 0m, $"average trade after fees {100m * average:0.000} %");
        return 0;
    }

    private static bool Compare(string period, Replay never, Func<long, bool> inside)
    {
        Lot[] lots = [.. never.Ladders.Where(l => inside(l.Start)).SelectMany(l => l.Lots).Where(l => l.Closed && l.Step > 0)];
        Lot[] after = [.. lots.Where(l => l.AfterFast)];
        Lot[] others = [.. lots.Where(l => !l.AfterFast)];
        decimal a = Average(after);
        decimal b = Average(others);
        Program.Print($"  {period}: after a fast step {after.Length} lots, average {100m * a:0.000} %; other lots at steps 2 to 4 {others.Length}, average {100m * b:0.000} %");
        return after.Length > 0 && others.Length > 0 && a < b;
    }

    private static decimal Average(IEnumerable<Lot> lots)
    {
        decimal[] returns = [.. lots.Select(l => l.Return)];
        return returns.Length == 0 ? 0m : returns.Average();
    }

    private static void Row(string name, Replay run)
    {
        Lot[] closed = [.. run.Lots.Where(l => l.Closed)];
        Program.Print($"{name,-9} return {100m * run.Return,8:0.00} %  max drawdown {100m * run.Drawdown,6:0.00} %  return / drawdown {run.Ratio,7:0.000}  lots {closed.Length,5}  average lot {100m * Average(closed),7:0.000} %  fees {run.Fills.Sum(f => f.Fee),9:0.00}");
    }

    private static void Mark(int number, bool passed, FormattableString text) =>
        Console.WriteLine($"{(passed ? "PASS" : "FAIL")} mark {number}: {FormattableString.Invariant(text)}");
}
