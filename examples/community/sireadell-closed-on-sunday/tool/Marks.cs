namespace Sireadell.ClosedOnSunday.Tool;

/// <summary>
/// <c>marks</c> judges the seven pass marks from three saved runs: the rule, both fixed days, and six other weekdays. The
/// second set of markets is shown in the same table and has no mark.
/// </summary>
internal static class Marks
{
    public static int Run(Dictionary<string, string> options)
    {
        string reports = options.GetValueOrDefault("reports", "./reports");
        string catalog = Program.Need(options, "catalog");
        SavedRun rule = SavedRun.Read(Program.Need(options, "rule"), options.GetValueOrDefault("result"), reports);
        SavedRun both = SavedRun.Read(Program.Need(options, "fixed"), null, reports);
        SavedRun days = SavedRun.Read(Program.Need(options, "weekdays"), null, reports);
        string[]? only = options.TryGetValue("only", out string? set) ? Markets.Set(set) : null;
        Dictionary<string, Tape> tapes = Check.Tapes(rule, catalog);

        List<Purchase> all = Only(Beside(rule.Arms[0], both, tapes), only);
        Stat main = Stat.Of(all, p => p.AgainstSplit);
        double sunday = Stat.Of(all, p => p.AgainstSunday).Mean, monday = Stat.Of(all, p => p.AgainstMonday).Mean;
        (string Name, double Mean)[] markets = [.. all.GroupBy(p => p.Market).Select(g => (g.Key, Stat.Of(g, p => p.AgainstSplit).Mean))];
        (int Year, double Mean)[] years = [.. all.GroupBy(p => p.Year).OrderBy(g => g.Key).Select(g => (g.Key, Stat.Of(g, p => p.AgainstSplit).Mean))];
        (int Shift, Stat Stat)[] weekdays = [.. days.Arms.Select(a => (a.Shift, Stat.Of(Only(Purchase.Of(a, tapes), only), p => p.AgainstSplit)))];
        (int Shift, Stat Stat) best = weekdays.MaxBy(d => d.Stat.Mean);
        double large = Stat.Of(all.Where(p => Math.Abs(p.Move ?? 0m) >= 50m), p => p.AgainstSplit).Mean;
        double small = Stat.Of(all.Where(p => p.Move is { } m && Math.Abs(m) < 50m), p => p.AgainstSplit).Mean;

        Program.Print($"{rule.RunId}: {main.Purchases} purchases in {main.Weeks} weeks. Gains are in cents for each 100 dollars, against half and half");
        if (options.TryGetValue("second", out string? file))
        {
            SavedRun second = SavedRun.Read(file, null, reports);
            List<Purchase> others = Beside(second.Arms[0], SavedRun.Read(Program.Need(options, "second-fixed"), null, reports), Check.Tapes(second, catalog));
            Check.Table(("marked", all), ("second set", others));
        }
        else
        {
            Check.Table(("marked", all));
        }

        foreach ((int shift, Stat stat) in weekdays)
        {
            Program.Print($"  the same rule {shift} days later   {stat}");
        }

        bool[] marks =
        [
            Mark(1, main.Mean >= 2.0, $"gain {main.Mean:0.00}, at least 2.00 wanted"),
            Mark(2, main.T >= 1.65, $"t {main.T:0.00}, at least 1.65 wanted"),
            Mark(3, sunday > 0.0 && monday > 0.0, $"{sunday:0.00} better than always Sunday and {monday:0.00} better than always Monday, both above 0 wanted"),
            Mark(4, 4 * markets.Count(m => m.Mean > 0.0) >= 3 * markets.Length, $"above 0 in {markets.Count(m => m.Mean > 0.0)} of {markets.Length} markets, 3 of 4 wanted ({string.Join(", ", markets.Select(m => FormattableString.Invariant($"{m.Name} {m.Mean:0.00}")))})"),
            Mark(5, main.Mean > best.Stat.Mean, $"{main.Mean:0.00} against {best.Stat.Mean:0.00} on the best of six other weekdays, {best.Shift} days later"),
            Mark(6, large > small, $"{large:0.00} after weekends that moved the price by 0.50 % or more, {small:0.00} after the others, more wanted"),
            Mark(7, 3 * years.Count(y => y.Mean > 0.0) >= 2 * years.Length, $"above 0 in {years.Count(y => y.Mean > 0.0)} of {years.Length} years, two thirds wanted ({string.Join(", ", years.Select(y => FormattableString.Invariant($"{y.Year} {y.Mean:0.00}")))})"),
        ];
        Program.Print($"{marks.Count(m => m)} of {marks.Length} marks met");
        return marks.All(m => m) ? 0 : 1;
    }

    /// <summary>The rule's purchases beside both fixed days, all three as the Engine filled them.</summary>
    private static List<Purchase> Beside(Arm rule, SavedRun both, Dictionary<string, Tape> tapes) =>
        Purchase.Of(rule, tapes, both.Arms.Single(a => a.First == true), both.Arms.Single(a => a.First == false));

    public static List<Purchase> Only(List<Purchase> all, string[]? markets) => markets is null ? all : [.. all.Where(p => markets.Contains(p.Market))];

    private static bool Mark(int number, bool passed, FormattableString text)
    {
        Console.WriteLine($"{(passed ? "MET    " : "NOT MET")} mark {number}: {FormattableString.Invariant(text)}");
        return passed;
    }
}
