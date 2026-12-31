using System.CommandLine;
using System.Globalization;

namespace ExitPilot.Tools;

/// <summary>
/// Compares the expected day of every validator with the day on which the line really reached it, on days that were not used to
/// make the rule. The expected day only uses what was known at the exit.
/// </summary>
internal static class PayoutDays
{
    private const string Header = "day,validators,picked,expected_utc,paid_utc,miss_hours,wait_days,average_wait_days,shortest_wait_days";
    private const double Hour = 3600;
    private const double Day = 86_400;

    public static Command Command()
    {
        Option<string> exits = new("--exits") { Description = "List of exits", DefaultValueFactory = _ => Options.List("exits-341-days.csv") };
        Option<string> file = new("--out") { Description = "File for the results", DefaultValueFactory = _ => "reports/payout-days.csv" };
        Command command = new("payout-days", "Test the expected payout day and the pick on 341 days that were not used to make the rule.") { exits, file };
        command.SetAction(parse => Run(parse.GetValue(exits)!, parse.GetValue(file)!));
        return command;
    }

    private static void Run(string exits, string file)
    {
        IReadOnlyList<LineReading> readings = Lists.ReadLine(Options.List("payout-line.csv"));
        PayoutLine real = new(readings, long.MaxValue);
        List<double> misses = [];
        List<string> rows = [];
        int inMargin = 0;
        int soonerThanAverage = 0;
        int nearTheFirst = 0;
        List<(double Sooner, bool Choice)> gains = [];
        List<IGrouping<string, ExitEntry>> days = [.. Lists.ReadExits(exits).GroupBy(e => e.Day)];
        foreach (IGrouping<string, ExitEntry> day in days)
        {
            long asked = day.First().Asked;
            PayoutLine line = new(readings, asked);
            Dictionary<int, double> paid = day.ToDictionary(e => e.Validator, e => real.Passes(e.Validator).First(p => p >= e.Unlock));
            foreach (ExitEntry exit in day)
            {
                double miss = Math.Abs(line.Expected(exit.Validator, exit.Unlock) - paid[exit.Validator]);
                misses.Add(miss);
                inMargin += miss <= PayoutLine.Margin(exit.Asked, exit.Unlock) * Day ? 1 : 0;
            }

            Pick pick = line.Choose([.. day.Select(e => (e.Validator, e.Unlock))]);
            double picked = paid[pick.Validator];
            soonerThanAverage += picked < paid.Values.Average() ? 1 : 0;
            gains.Add(((paid.Values.Average() - picked) / Day, paid.Values.Average() - paid.Values.Min() > Day / 2));
            nearTheFirst += picked <= paid.Values.Min() + (Day / 2) ? 1 : 0;
            rows.Add(string.Create(CultureInfo.InvariantCulture,
                $"{day.Key},{paid.Count},{pick.Validator},{Lists.Utc(pick.Expected)},{Lists.Utc((long)picked)},{(pick.Expected - picked) / Hour:0.0},{(picked - asked) / Day:0.00},{(paid.Values.Average() - asked) / Day:0.00},{(paid.Values.Min() - asked) / Day:0.00}"));
        }

        misses.Sort();
        Lists.Write(file, Header, rows);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{misses.Count} validators on {days.Count} days. Middle miss {misses[misses.Count / 2] / Hour:0.0} hours."));
        Console.WriteLine($"Within a day of the expected time: {Share(misses.Count(m => m < Day), misses.Count)}. Within the margin of the promise: {Share(inMargin, misses.Count)}.");
        Console.WriteLine($"The pick was paid sooner than the average of its block on {Share(soonerThanAverage, days.Count)} of the days, and within half a day of the first one on {Share(nearTheFirst, days.Count)}.");
        List<double> choice = [.. gains.Where(g => g.Choice).Select(g => g.Sooner)];
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"It was paid {gains.Average(g => g.Sooner):0.0} days sooner than the average, and {choice.DefaultIfEmpty().Average():0.0} days on the {choice.Count} days on which the first of the block was more than half a day ahead of the average."));
        Console.WriteLine($"Written to {file}.");
    }

    private static string Share(int part, int whole) => (100.0 * part / whole).ToString("0.0", CultureInfo.InvariantCulture) + "%";
}
