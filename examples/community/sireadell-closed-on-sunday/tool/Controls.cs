namespace Sireadell.ClosedOnSunday.Tool;

/// <summary>
/// <c>controls</c>: questions that need many small runs. They use the replay, which must first equal the Engine on the
/// saved run that is named.
/// </summary>
internal static class Controls
{
    private static readonly int[] Firsts = [39, 42, 45, 48];
    private static readonly int[] Seconds = [51, 54, 57, 60, 63, 66, 72, 84];

    public static int Run(Dictionary<string, string> options)
    {
        SavedRun run = SavedRun.Read(Program.Need(options, "rule"), options.GetValueOrDefault("result"), options.GetValueOrDefault("reports", "./reports"));
        Dictionary<string, Tape> tapes = Check.Tapes(run, Program.Need(options, "catalog"));
        Arm arm = run.Arms[0];
        if (!Check.Verify(arm, tapes))
        {
            return 1;
        }

        string[]? only = options.TryGetValue("only", out string? set) ? Markets.Set(set) : null;
        List<Purchase> all = Marks.Only(Purchase.Of(arm, tapes), only);
        Stat main = Stat.Of(all, p => p.AgainstSplit);
        Program.Print($"\nAll figures: cents more for each 100 dollars than half and half, each week counted once");
        Program.Print($"the rule                                 {main}");
        Program.Print($"the opposite choice each week            {Stat.Of(all.Select(p => p with { Paid = p.First ? p.Monday : p.Sunday }), p => p.AgainstSplit)}");
        foreach (decimal dearer in new[] { 1m, 5m, 10m })
        {
            // Sunday costs more at both places: for the rule when it buys then, and for the half that always does. So the line that
            // suffers is the one against always Monday.
            decimal factor = 1m + (dearer / 10_000m);
            Purchase[] worse = [.. all.Select(p => p with { Sunday = p.Sunday * factor, Paid = p.First ? p.Paid * factor : p.Paid })];
            Program.Print($"every Sunday purchase {dearer,2:0} cents dearer       {Stat.Of(worse, p => p.AgainstSplit)}");
            Program.Print($"  the same against always Monday         {Stat.Of(worse, p => p.AgainstMonday)}");
        }

        Program.Print($"largest and smallest 1 % of gains cut    {Stat.Of(Cut(all), p => p.AgainstSplit)}");
        foreach (string market in all.Select(p => p.Market).Distinct())
        {
            Program.Print($"without {market,-9}                        {Stat.Of(all.Where(p => p.Market != market), p => p.AgainstSplit)}");
        }

        int count = Program.Number(options, "random", 1000);
        Random random = new(Program.Number(options, "seed", 1));
        double[] coins = [.. Enumerable.Range(0, count).Select(_ => Stat.Of([.. all.Select(p => p with { Paid = random.Next(2) == 0 ? p.Sunday : p.Monday })], p => p.AgainstSplit).Mean).Order()];
        Program.Print($"\na coin toss for every purchase, {count} times: middle {coins[count / 2]:0.0}, 5 % to 95 % {coins[count / 20]:0.0} to {coins[count * 19 / 20]:0.0}, the rule is above {coins.Count(c => c < main.Mean)} of them");

        double[] weeks = [.. all.GroupBy(p => p.Friday).Select(g => g.Average(p => (double)p.AgainstSplit))];
        foreach (double part in new[] { 1.0, 0.6 })
        {
            // Draws a test of 152 weeks from these weeks, with the gain made smaller, and counts how often marks 1 and 2 hold.
            double shift = weeks.Average() * (1.0 - part);
            double[][] tests = [.. Enumerable.Range(0, 5_000).Select(_ => Enumerable.Range(0, 152).Select(_ => weeks[random.Next(weeks.Length)] - shift).ToArray())];
            Program.Print($"152 weeks drawn from these, gain times {part:0.0}: at least 2.00 in {100.0 * tests.Count(t => t.Average() >= 2.0) / tests.Length:0} %, t at least 1.65 in {100.0 * tests.Count(t => Stat.TOf(t) >= 1.65) / tests.Length:0} %");
        }

        Program.Print($"\nother hours: first purchase down, second purchase across, hours after Friday 21:00. The rule is 48 and 60");
        Console.WriteLine($"  {"",4}{string.Concat(Seconds.Select(s => $"{s,8}"))}");
        int above = 0;
        foreach (int first in Firsts)
        {
            double[] row = [.. Seconds.Select(second => Stat.Of(Marks.Only(Other(arm, tapes, new Hours(first - 1, first, second)), only), p => p.AgainstSplit).Mean)];
            above += row.Count(g => g > 0.0);
            Console.WriteLine($"  {first,4}{string.Concat(row.Select(g => FormattableString.Invariant($"{g,8:0.0}")))}");
        }

        Program.Print($"  above 0: {above} of {Firsts.Length * Seconds.Length}");
        return 0;
    }

    /// <summary>The same arm at other hours, in the replay.</summary>
    private static List<Purchase> Other(Arm arm, Dictionary<string, Tape> tapes, Hours hours)
    {
        List<Purchase> all = [];
        for (int i = 0; i < arm.Markets.Length; i++)
        {
            Tape tape = tapes[arm.Markets[i]];
            foreach (long friday in Replay.Fridays(tape, arm.Shift, hours))
            {
                decimal? Paid(bool? first) => Replay.Price(Replay.Week(tape, friday, first, arm.Amounts[i], arm.MinShare, hours));
                if (Paid(null) is { } paid && Paid(true) is { } sunday && Paid(false) is { } monday)
                {
                    all.Add(new Purchase(tape.Symbol, friday, Replay.Cheaper(tape, friday, friday + hours.First, hours), paid, sunday, monday, null, null, 0m, arm.Amounts[i]));
                }
            }
        }

        return all;
    }

    private static List<Purchase> Cut(List<Purchase> all)
    {
        Purchase[] order = [.. all.OrderBy(p => p.AgainstSplit)];
        int edge = order.Length / 100;
        return [.. order[edge..^edge]];
    }
}
