namespace Sireadell.PokerRegret.Tool;

/// <summary>Pass marks 2 to 6, from the saved results of the submitted run and its controls.</summary>
internal static class Marks
{
    /// <summary>1 January 2022, 00:00 UTC. The candle stamped with it is the last one of the first half.</summary>
    private const long Split = 1_640_995_200_000_000_000L;

    private sealed record Row(Performance Whole, Performance First, Performance Second, decimal FeesPerYear);

    public static int Run(Dictionary<string, string> options)
    {
        string catalog = Program.Need(options, "catalog");
        Row regret = Read(options, "regret", catalog);
        Row mix = Read(options, "constant-mix", catalog);
        Row noClip = Read(options, "no-clip", catalog);
        foreach (string extra in new[] { "trend90", "buy-and-hold" }.Where(options.ContainsKey))
        {
            Read(options, extra, catalog);
        }

        bool[] marks =
        [
            Mark(2, regret.Whole.Beats(mix.Whole), "return / drawdown above the constant mix, full period"),
            Mark(3, regret.First.Beats(mix.First) && regret.Second.Beats(mix.Second), "the same up to the end of 2021 and from 2022 on, each alone"),
            Mark(4, regret.Whole.DrawdownPercent <= 30m, "maximum drawdown at most 30 %"),
            Mark(5, regret.FeesPerYear <= 1.5m, "fees at most 1.5 % of average equity a year"),
        ];

        // Not needed for success: it only says whether the poker step added anything.
        Mark(6, regret.Whole.Beats(noClip.Whole), "return / drawdown above the older rule without the clip");
        return marks.All(m => m) ? 0 : 1;
    }

    private static bool Mark(int number, bool passed, string text)
    {
        Console.WriteLine($"{(passed ? "PASS" : "FAIL")} mark {number}: {text}");
        return passed;
    }

    private static Row Read(Dictionary<string, string> options, string name, string catalog)
    {
        Replay run = Replay.Load(Program.Need(options, name), catalog);
        List<Point> first = [.. run.Points.Where(p => p.At <= Split)];
        List<Point> second = [.. run.Points.Where(p => p.At > Split)];
        if (first.Count == 0 || second.Count == 0)
        {
            throw new InvalidOperationException($"{name}: mark 3 needs candles both before and after the start of 2022.");
        }

        Row row = new(
            Performance.Of(run.StartCash, run.Points.Select(p => p.Equity)),
            Performance.Of(run.StartCash, first.Select(p => p.Equity)),
            Performance.Of(first[^1].Equity, second.Select(p => p.Equity)),
            Check.FeesPerYear(run));
        Print(name, "full period", row.Whole);
        Print(name, "to 2021", row.First);
        Print(name, "from 2022", row.Second);
        Console.WriteLine(FormattableString.Invariant($"{name,-13} fees {row.FeesPerYear:0.000} % of average equity a year"));
        return row;
    }

    private static void Print(string name, string period, Performance p) => Console.WriteLine(FormattableString.Invariant(
        $"{name,-13} {period,-11} return {p.ReturnPercent,9:0.00} %  max drawdown {p.DrawdownPercent,6:0.00} %  return / drawdown {p.Ratio:0.000}"));
}
