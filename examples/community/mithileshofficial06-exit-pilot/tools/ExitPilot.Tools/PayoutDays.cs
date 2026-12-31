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
        List<Forecasts> forecasts = [];
        List<string> rows = [];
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
                (double last, double round) = LastRound(line, exit.Validator);
                double same = last + (Math.Ceiling((exit.Unlock - last) / round) * round);
                forecasts.Add(new Forecasts(
                    PayoutLine.Margin(exit.Asked, exit.Unlock) > 1,
                    miss <= PayoutLine.Margin(exit.Asked, exit.Unlock) * Day,
                    miss,
                    Math.Abs(same - paid[exit.Validator]),
                    Math.Abs(exit.Unlock + (round / 2) - paid[exit.Validator]),
                    paid[exit.Validator] - exit.Unlock));
            }

            Pick pick = line.Choose([.. day.Select(e => (e.Validator, e.Unlock))]);
            double picked = paid[pick.Validator];
            soonerThanAverage += picked < paid.Values.Average() ? 1 : 0;
            gains.Add(((paid.Values.Average() - picked) / Day, paid.Values.Average() - paid.Values.Min() > Day / 2));
            nearTheFirst += picked <= paid.Values.Min() + (Day / 2) ? 1 : 0;
            rows.Add(string.Create(CultureInfo.InvariantCulture,
                $"{day.Key},{paid.Count},{pick.Validator},{Lists.Utc(pick.Expected)},{Lists.Utc((long)picked)},{(pick.Expected - picked) / Hour:0.0},{(picked - asked) / Day:0.00},{(paid.Values.Average() - asked) / Day:0.00},{(paid.Values.Min() - asked) / Day:0.00}"));
        }

        Lists.Write(file, Header, rows);
        Show($"All validators on {days.Count} days", forecasts);
        Show("Of these, the ones whose ETH unlocked more than 20 days after the exit", [.. forecasts.Where(f => f.Long)]);
        Console.WriteLine($"The pick was paid sooner than the average of its block on {Share(soonerThanAverage, days.Count)} of the days, and within half a day of the first one on {Share(nearTheFirst, days.Count)}.");
        List<double> choice = [.. gains.Where(g => g.Choice).Select(g => g.Sooner)];
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"It was paid {gains.Average(g => g.Sooner):0.0} days sooner than the average, and {choice.DefaultIfEmpty().Average():0.0} days on the {choice.Count} days on which the first of the block was more than half a day ahead of the average."));
        Console.WriteLine($"Written to {file}.");
    }

    /// <summary>When the line passed this validator last, and how long it had been on its way since the time before.</summary>
    private static (double Last, double Round) LastRound(PayoutLine line, int validator)
    {
        IReadOnlyList<double> passes = line.Passes(validator);
        for (int number = validator; passes.Count < 2; number -= 1000)
        {
            // A new validator has no two passes yet. The nearest one below it that has them stands in.
            passes = line.Passes(number);
        }

        return (passes[^1], passes[^1] - passes[^2]);
    }

    private static double Middle(IEnumerable<double> values)
    {
        List<double> sorted = [.. values.Order()];
        return sorted[sorted.Count / 2];
    }

    private static void Show(string group, List<Forecasts> forecasts)
    {
        Console.WriteLine($"{group}: {forecasts.Count}");
        if (forecasts.Count == 0)
        {
            return;
        }

        double usual = Middle(forecasts.Select(f => f.Delay));
        Show("ExitPilot", [.. forecasts.Select(f => f.Miss)]);
        Console.WriteLine($"  {"  within its margin",-26}{Share(forecasts.Count(f => f.InMargin), forecasts.Count),7}");
        Show("The last round again", [.. forecasts.Select(f => f.SameRound)]);
        Show("Unlock plus half a round", [.. forecasts.Select(f => f.HalfRound)]);
        Show(string.Create(CultureInfo.InvariantCulture, $"Unlock plus {usual / Day:0.0} days"), [.. forecasts.Select(f => Math.Abs(f.Delay - usual))]);
    }

    private static void Show(string rule, List<double> misses) => Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"  {rule,-26}{Share(misses.Count(m => m < Day), misses.Count),7} within a day, middle miss {Middle(misses) / Hour,5:0.0} hours"));

    private static string Share(int part, int whole) => (100.0 * part / whole).ToString("0.0", CultureInfo.InvariantCulture) + "%";

    /// <summary>One validator: how far three forecasts were from the real payout, and how long after the unlock it came. All in seconds.</summary>
    /// <param name="Long">The ETH unlocked more than 20 days after the exit.</param>
    /// <param name="InMargin">ExitPilot's rule was right within the margin of the promise, one day or three.</param>
    /// <param name="Miss">ExitPilot's rule.</param>
    /// <param name="SameRound">The next rounds take as long as the last one.</param>
    /// <param name="HalfRound">Half a round after the unlock, without a look at the line.</param>
    /// <param name="Delay">Time between unlock and payout.</param>
    private sealed record Forecasts(bool Long, bool InMargin, double Miss, double SameRound, double HalfRound, double Delay);
}
