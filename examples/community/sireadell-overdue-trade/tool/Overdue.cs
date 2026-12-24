using System.Globalization;

namespace Sireadell.OverdueTrade.Tool;

/// <summary>
/// Pass mark 1. In runs with no clock (control A), what did each trade earn from the moment it became overdue to its
/// real exit? Each result is given as <c>path|candle series</c>, several separated by commas, and they are pooled.
/// </summary>
internal static class Overdue
{
    private const int Enough = 40;
    private const double Mark = 0.05;

    public static int Run(Dictionary<string, string> options)
    {
        string catalog = Program.Need(options, "catalog");
        decimal stop = Program.Decimal(options, "stop", 0.08m);
        decimal target = Program.Decimal(options, "target", 0.16m);
        decimal fee = Program.Decimal(options, "fee", 0.001m);

        List<double> pooled = [];
        foreach (string source in Program.Need(options, "results").Split(','))
        {
            string[] parts = source.Split('|');
            if (parts.Length != 2)
            {
                throw new ArgumentException($"Expected <result.json>|<candle series>, got '{source}'.");
            }

            Replay run = Replay.Load(parts[0], catalog, parts[1]);
            if (run.Trips.Any(t => t.Reason == "clock"))
            {
                throw new ArgumentException($"{parts[0]} has clock exits. This measure needs a run with exitClock none.");
            }

            List<double> own = [];
            foreach (RoundTrip trip in run.Trips)
            {
                if (Measures.After(trip, run.Bars, stop, target, fee) is { } after)
                {
                    own.Add((double)after.Risks);
                    Console.WriteLine(FormattableString.Invariant(
                        $"{parts[1]} entry {Stamp(trip.EntryAt)} at {trip.EntryPrice:0.00}, overdue {Stamp(after.OverdueAt)}, sale {after.SalePrice:0.00}, real exit {Stamp(after.ExitAt)} at {after.ExitPrice:0.00} ({after.Reason}): {after.Risks:+0.000;-0.000} risks"));
                }
            }

            int openOverdue = run.Trips.Count(t => t.ExitAt is null && Measures.OverdueIndex(t, run.Bars, stop, target) is not null);
            Print(parts[1], Average.Of(own));
            Console.WriteLine($"{parts[1]}: {openOverdue} overdue trade(s) still open at the end, left out");
            pooled.AddRange(own);
        }

        Average all = Average.Of(pooled);
        Print("pooled", all);
        string verdict = all.Count < Enough ? "NOT ENOUGH EVIDENCE" : all.Mean <= Mark ? "PASS" : "FAIL";
        Console.WriteLine(FormattableString.Invariant($"{verdict} mark 1: mean at most +{Mark:0.00} with at least {Enough} overdue trades"));
        return verdict == "PASS" ? 0 : 1;
    }

    private static void Print(string name, Average a) => Console.WriteLine(FormattableString.Invariant(
        $"{name}: {a.Count} overdue trades, mean {a.Mean:+0.000;-0.000} risks after the overdue moment (95 % {a.Low:+0.000;-0.000} to {a.High:+0.000;-0.000})"));

    private static string Stamp(long nanos) =>
        DateTimeOffset.FromUnixTimeMilliseconds(nanos / 1_000_000).UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
