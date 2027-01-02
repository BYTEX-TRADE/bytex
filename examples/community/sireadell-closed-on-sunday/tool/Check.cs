using System.Globalization;
using System.Text;

namespace Sireadell.ClosedOnSunday.Tool;

/// <summary>
/// <c>check</c>: is a saved run what the candles and the rule give when both are worked out again, did any choice need a
/// price from the future, and what did each purchase cost.
/// </summary>
internal static class Check
{
    public static int Run(Dictionary<string, string> options)
    {
        SavedRun run = SavedRun.Read(Program.Need(options, "config"), options.GetValueOrDefault("result"), options.GetValueOrDefault("reports", "./reports"));
        Dictionary<string, Tape> tapes = Tapes(run, Program.Need(options, "catalog"));
        Program.Print($"{run.RunId}");
        bool passed = Program.Say(run.Faulted == 0, $"strategies that failed: {run.Faulted}");
        foreach (Arm arm in run.Arms)
        {
            passed &= Verify(arm, tapes);
        }

        foreach (Arm arm in run.Arms.Where(a => a.First is null))
        {
            List<Purchase> purchases = Purchase.Of(arm, tapes);
            Report(arm, purchases);
            if (options.TryGetValue("csv", out string? csv) && arm == run.Arms.First(a => a.First is null))
            {
                Write(csv, purchases);
            }
        }

        return passed ? 0 : 1;
    }

    public static Dictionary<string, Tape> Tapes(SavedRun run, string catalog) =>
        run.Arms.SelectMany(a => a.Markets).Distinct().ToDictionary(m => m, m => Tape.Read(catalog, m), StringComparer.Ordinal);

    /// <summary>Compares every fill, and asks of every purchase whether the rule could have known.</summary>
    public static bool Verify(Arm arm, IReadOnlyDictionary<string, Tape> tapes)
    {
        int same = 0, expected = 0, saved = 0, weeks = 0, one = 0, foreseen = 0, asked = 0, part = 0, over = 0;
        for (int i = 0; i < arm.Markets.Length; i++)
        {
            Tape tape = tapes[arm.Markets[i]];
            Dictionary<long, List<Fill>> own = Purchase.Weeks(arm, tape.Symbol);
            foreach (long friday in Replay.Fridays(tape, arm.Shift, arm.Hours))
            {
                weeks++;
                List<Fill> again = Replay.Week(tape, friday, arm.First, arm.Amounts[i], arm.MinShare, arm.Hours);
                List<Fill> fills = own.GetValueOrDefault(friday, []);
                own.Remove(friday);
                (expected, saved, same) = (expected + again.Count, saved + fills.Count, same + again.Intersect(fills).Count());
                if (fills.Count == 0)
                {
                    Program.Print($"  {tape.Symbol}, week of {Markets.Stamp(friday)}: nothing was bought");
                    continue;
                }

                decimal spent = fills.Sum(f => f.Price * f.Coins);
                bool coins = fills.All(f => f.Coins > 0m);
                one += coins && spent <= arm.Amounts[i] ? 1 : 0;
                over += spent > arm.Amounts[i] ? 1 : 0;
                part += spent < (1m - arm.MinShare) * arm.Amounts[i] ? 1 : 0;
                if (arm.First is null)
                {
                    asked++;
                    foreseen += Known(tape, friday, fills[0].Sent, arm.Hours) ? 0 : 1;
                }
            }

            // Orders of a last week that the candles do not hold to its end are left out of the count, others are not.
            int beyond = own.Where(w => w.Key + arm.Hours.Second + 1 <= tape.Last).Sum(w => w.Value.Count);
            saved += beyond;
        }

        bool passed = Program.Say(same == expected && same == saved && saved > 0, $"{arm.Id}: {same} of {saved} fills are those of the replay, which has {expected}");
        passed &= Program.Say(one == weeks, $"{arm.Id}: one purchase a week and never more than its amount in {one} of {weeks} weeks; {part} could not be spent in full");
        if (arm.First is null)
        {
            passed &= Program.Say(foreseen == 0, $"{arm.Id}: {foreseen} of {asked} choices need a candle that ended after the order was sent, or break the rule");
        }

        return passed;
    }

    /// <summary>
    /// Whether the choice follows from candles that had ended when the order was sent. The tape refuses any later one.
    /// </summary>
    public static bool Known(Tape tape, long friday, long sent, Hours hours)
    {
        long since = sent - friday;
        if (since < hours.First)
        {
            return false;
        }

        bool cheaper = Replay.Cheaper(tape, friday, sent, hours);
        return since < hours.Second ? cheaper : !cheaper || !Enumerable.Range((int)hours.First, hours.Second - hours.First).Any(h => tape.Alive(friday + h));
    }

    /// <summary>What the purchases cost, against both fixed days and against half on each.</summary>
    public static void Report(Arm arm, List<Purchase> all)
    {
        if (all.Count == 0)
        {
            return;
        }

        Program.Print($"\n{arm.Id}: what 100 dollars bought, in cents more than (minus: less than)");
        Program.Print($"  half and half   {Stat.Of(all, p => p.AgainstSplit)}");
        Program.Print($"  always Sunday   {Stat.Of(all, p => p.AgainstSunday)}");
        Program.Print($"  always Monday   {Stat.Of(all, p => p.AgainstMonday)}");
        Program.Print($"  one purchase: standard deviation {Deviation(all):0}, worst twentieth below {Quantile(all, 0.05):0}, best twentieth above {Quantile(all, 0.95):0}, middle {Quantile(all, 0.5):0.0}");

        Program.Print($"\n{arm.Id}: average price paid for one coin");
        foreach (IGrouping<string, Purchase> m in all.GroupBy(p => p.Market))
        {
            decimal Average(Func<Purchase, decimal> price) => m.Count() / m.Sum(p => 1m / price(p));
            decimal saved = m.Sum(p => p.Amount * p.AgainstSplit / 10_000m);
            Program.Print($"  {m.Key,-9} rule {Average(p => p.Paid):0.00000}  Sunday {Average(p => p.Sunday):0.00000}  Monday {Average(p => p.Monday):0.00000}  bought on Sunday {m.Count(p => p.First)} of {m.Count()}  spent {m.Sum(p => p.Spent):0.00} {Markets.Split(m.Key).Paid}  ahead of half and half by {saved:0.00}");
        }

        Program.Print($"\n{arm.Id}: against half and half, by market and by year of the Friday, purchases in brackets");
        Table(("all markets", all));

        Program.Print($"\n{arm.Id}: against half and half, by kind of weekend");
        Program.Print($"  price moved 50 cents or more on 100    {Stat.Of(all.Where(p => Math.Abs(p.Move ?? 0m) >= 50m), p => p.AgainstSplit)}");
        Program.Print($"  price moved less                       {Stat.Of(all.Where(p => p.Move is { } m && Math.Abs(m) < 50m), p => p.AgainstSplit)}");
        Program.Print($"  cheaper than on Friday                 {Stat.Of(all.Where(p => p.Move < 0m), p => p.AgainstSplit)}");
        Program.Print($"  dearer or equal                        {Stat.Of(all.Where(p => p.Move >= 0m), p => p.AgainstSplit)}");
        Program.Print($"  a price was missing, bought on Monday  {Stat.Of(all.Where(p => p.Move is null), p => p.AgainstSplit)}");
        Program.Print($"  New York in summer time                {Stat.Of(all.Where(p => Season.Summer(p.Friday)), p => p.AgainstSplit)}");
        Program.Print($"  New York in winter time                {Stat.Of(all.Where(p => !Season.Summer(p.Friday)), p => p.AgainstSplit)}");
        Program.Print($"  a holiday on the Friday or the Monday  {Stat.Of(all.Where(p => Season.Holiday(p.Friday)), p => p.AgainstSplit)}");
    }

    /// <summary>One line for each market and one for each group of markets, by year. Each week counts once in a group.</summary>
    public static void Table(params (string Name, List<Purchase> Purchases)[] groups)
    {
        int[] years = [.. groups.SelectMany(g => g.Purchases).Select(p => p.Year).Distinct().Order()];
        Console.WriteLine($"  {"",-11}{string.Concat(years.Select(y => $"{y,12}"))}{"all",12}{"t",6}{"better",9}{"Sunday",8}{"Monday",8}");
        foreach ((string name, List<Purchase> purchases) in groups)
        {
            foreach (IGrouping<string, Purchase> market in purchases.GroupBy(p => p.Market))
            {
                Row(market.Key, [.. market], years);
            }

            Row(name, purchases, years);
            Spread(purchases, years);
        }

        if (groups.Length > 1)
        {
            List<Purchase> together = [.. groups.SelectMany(g => g.Purchases)];
            Row("together", together, years);
            Spread(together, years);
        }
    }

    private static void Spread(List<Purchase> purchases, int[] years) =>
        Console.WriteLine($"  {"  its t",-11}{string.Concat(years.Select(y => FormattableString.Invariant($"{Stat.Of(purchases.Where(p => p.Year == y), p => p.AgainstSplit).T,12:0.0}")))}");

    private static void Row(string name, List<Purchase> some, int[] years)
    {
        Stat own = Stat.Of(some, p => p.AgainstSplit);
        Program.Print($"  {name,-11}{string.Concat(years.Select(y => Cell(some.Where(p => p.Year == y))))}{Cell(some)}{own.T,6:0.0}{own.Better,7:0} %{Stat.Of(some, p => p.AgainstSunday).Mean,8:0.0}{Stat.Of(some, p => p.AgainstMonday).Mean,8:0.0}");
    }

    private static string Cell(IEnumerable<Purchase> some)
    {
        Stat s = Stat.Of(some, p => p.AgainstSplit);
        return s.Purchases == 0 ? $"{"",12}" : string.Create(CultureInfo.InvariantCulture, $"{string.Create(CultureInfo.InvariantCulture, $"{s.Mean:0.0} ({s.Purchases})"),12}");
    }

    private static double Deviation(List<Purchase> all)
    {
        double mean = all.Average(p => (double)p.AgainstSplit);
        return Math.Sqrt(all.Average(p => Math.Pow((double)p.AgainstSplit - mean, 2)));
    }

    private static decimal Quantile(List<Purchase> all, double share) => all.Select(p => p.AgainstSplit).Order().ElementAt((int)(share * (all.Count - 1)));

    /// <summary>One line for each purchase.</summary>
    private static void Write(string path, List<Purchase> all)
    {
        StringBuilder text = new("friday_utc,market,friday_close,sunday_close,bought,price_paid,price_sunday,price_monday,cents_per_100_against_half_and_half,against_sunday,against_monday\n");
        foreach (Purchase p in all.OrderBy(p => p.Friday).ThenBy(p => p.Market, StringComparer.Ordinal))
        {
            text.Append(CultureInfo.InvariantCulture, $"{Markets.Time(p.Friday):yyyy-MM-dd},{p.Market},{p.FridayClose:G29},{p.SundayClose:G29},{(p.First ? "sunday" : "monday")},{p.Paid:0.########},{p.Sunday:0.########},{p.Monday:0.########},{p.AgainstSplit:0.00},{p.AgainstSunday:0.00},{p.AgainstMonday:0.00}\n");
        }

        File.WriteAllText(path, text.ToString());
        Program.Print($"\n{all.Count} purchases written to {path}");
    }
}

/// <summary>Clock changes and holidays. Only the report uses them: the rule knows neither.</summary>
internal static class Season
{
    /// <summary>Whether New York is on summer time on the Sunday: from the second Sunday of March to the first of November.</summary>
    public static bool Summer(long friday)
    {
        DateTime sunday = Markets.Time(friday).Date.AddDays(2);
        return sunday >= Sunday(sunday.Year, 3, 2) && sunday < Sunday(sunday.Year, 11, 1);
    }

    /// <summary>Good Friday, Easter Monday, 25 and 26 December and 1 January, when they fall on the Friday or the Monday.</summary>
    public static bool Holiday(long friday)
    {
        DateTime day = Markets.Time(friday).Date;
        return Closed(day) || Closed(day.AddDays(3)) || day.AddDays(2) == Easter(day.Year);
    }

    private static bool Closed(DateTime day) => day is { Month: 12, Day: 25 or 26 } or { Month: 1, Day: 1 };

    private static DateTime Sunday(int year, int month, int which)
    {
        DateTime first = new(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        return first.AddDays(((7 - (int)first.DayOfWeek) % 7) + (7 * (which - 1)));
    }

    /// <summary>Easter Sunday by the usual arithmetic of the Gregorian calendar (Meeus, Jones, Butcher).</summary>
    public static DateTime Easter(int year)
    {
        int a = year % 19, b = year / 100, c = year % 100;
        int h = ((19 * a) + b - (b / 4) - ((b - ((b + 8) / 25) + 1) / 3) + 15) % 30;
        int l = (32 + (2 * (b % 4)) + (2 * (c / 4)) - h - (c % 4)) % 7;
        int m = (a + (11 * h) + (22 * l)) / 451;
        int n = h + l - (7 * m) + 114;
        return new DateTime(year, n / 31, (n % 31) + 1, 0, 0, 0, DateTimeKind.Utc);
    }
}
