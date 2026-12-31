using System.CommandLine;
using System.Globalization;

namespace ExitPilot.Tools;

/// <summary>
/// The expected payout of every validator that was still waiting when this entry was made. With a newer payout line, the same
/// command shows which of them have been paid since then, and how far off the forecast was.
/// </summary>
internal static class Forecast
{
    private const string Header = "day,validator,asked_utc,unlock_utc,expected_utc,margin_days,paid_utc,miss_hours";
    private const double Hour = 3600;
    private const double Day = 86_400;

    public static Command Command()
    {
        Option<string> exits = new("--exits") { Description = "List of exits", DefaultValueFactory = _ => Options.List("exits-open.csv") };
        Option<string> line = new("--line") { Description = "Readings of the payout line, from 'chain line'", DefaultValueFactory = _ => Options.List("payout-line.csv") };
        Option<string> file = new("--out") { Description = "File for the results", DefaultValueFactory = _ => "reports/forecast.csv" };
        Command command = new("forecast", "Expected payout of every validator that was still waiting, compared with the payouts so far.") { exits, line, file };
        command.SetAction(parse => Run(parse.GetValue(exits)!, parse.GetValue(line)!, parse.GetValue(file)!));
        return command;
    }

    private static void Run(string exits, string line, string file)
    {
        IReadOnlyList<LineReading> readings = Lists.ReadLine(line);
        PayoutLine real = new(readings, long.MaxValue);
        List<string> rows = [];
        List<double> misses = [];
        int inMargin = 0;
        foreach (IGrouping<string, ExitEntry> day in Lists.ReadExits(exits).GroupBy(e => e.Day))
        {
            PayoutLine known = new(readings, day.First().Asked);
            foreach (ExitEntry exit in day)
            {
                long expected = known.Expected(exit.Validator, exit.Unlock);
                int margin = PayoutLine.Margin(exit.Asked, exit.Unlock);
                string outcome = ",";
                if (real.Passes(exit.Validator).Where(p => p >= exit.Unlock).Select(p => (double?)p).FirstOrDefault() is double paid)
                {
                    misses.Add(Math.Abs(expected - paid));
                    inMargin += misses[^1] <= margin * Day ? 1 : 0;
                    outcome = string.Create(CultureInfo.InvariantCulture, $"{Lists.Utc((long)paid)},{(expected - paid) / Hour:0.0}");
                }

                rows.Add($"{exit.Day},{exit.Validator},{Lists.Utc(exit.Asked)},{Lists.Utc(exit.Unlock)},{Lists.Utc(expected)},{margin},{outcome}");
            }
        }

        misses.Sort();
        Lists.Write(file, Header, rows);
        Console.WriteLine($"{rows.Count} validators, last reading of the payout line {Lists.Utc(readings[^1].Time)} UTC. Paid so far: {misses.Count}, still waiting: {rows.Count - misses.Count}.");
        if (misses.Count > 0)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Within the margin: {inMargin} of {misses.Count}. Middle miss {misses[misses.Count / 2] / Hour:0.0} hours, largest {misses[^1] / Hour:0.0}."));
        }

        Console.WriteLine($"Written to {file}.");
    }
}
