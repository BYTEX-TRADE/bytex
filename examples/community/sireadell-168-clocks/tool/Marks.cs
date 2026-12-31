using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Sireadell.Clocks168.Tool;

/// <summary>The figures of one run that the marks are judged on.</summary>
/// <param name="Mode">ensemble, single, team or hold.</param>
/// <param name="Teams">For a team: how many teams the clocks were dealt into.</param>
/// <param name="Clock">The clock of a single, or the number of the team.</param>
/// <param name="Final">Account value at the last close, USDT.</param>
/// <param name="YearlyPercent">Compound return a year, in per cent.</param>
/// <param name="DrawdownPercent">Largest fall from an earlier best, in per cent, as a positive number.</param>
/// <param name="Fees">All fees paid, USDT.</param>
/// <param name="Fills">Number of fills.</param>
public sealed record RunFigures(string Mode, int Teams, int Clock, decimal Final, decimal YearlyPercent, decimal DrawdownPercent, decimal Fees, int Fills);

/// <summary>One pass mark, with the figure measured and the limit it was held against.</summary>
public sealed record Mark(int Number, string Text, decimal Measured, decimal Limit, bool Passed);

/// <summary>
/// Judges the five marks the entry fixed before any run, from the table and the <c>result.json</c> files the Engine wrote.
/// </summary>
public static class Marks
{
    private const int Clocks = 168;
    private const double SecondsPerYear = 365.25 * 86_400;

    /// <summary>
    /// The value a share <paramref name="p"/> of the way up the sorted list, straight-line between neighbours: position
    /// (n - 1) x p counted from zero. The median of 168 is then the mean of the 84th and the 85th.
    /// </summary>
    public static decimal Percentile(IEnumerable<decimal> values, decimal p)
    {
        decimal[] sorted = [.. values.Order()];
        if (sorted.Length == 0)
        {
            throw new InvalidOperationException("There is nothing to take a percentile of.");
        }

        decimal position = (sorted.Length - 1) * p;
        int below = (int)Math.Floor(position);
        int above = Math.Min(below + 1, sorted.Length - 1);
        return sorted[below] + ((position - below) * (sorted[above] - sorted[below]));
    }

    /// <summary>The gap between the 95th and the 5th percentile of final equity.</summary>
    public static decimal Spread(IEnumerable<RunFigures> runs)
    {
        decimal[] finals = [.. runs.Select(r => r.Final)];
        return Percentile(finals, 0.95m) - Percentile(finals, 0.05m);
    }

    /// <summary>The five marks, in the order and with the limits of the README.</summary>
    public static IReadOnlyList<Mark> Judge(RunFigures ensemble, RunFigures even, RunFigures odd, IReadOnlyList<RunFigures> singles)
    {
        ArgumentNullException.ThrowIfNull(ensemble);
        ArgumentNullException.ThrowIfNull(even);
        ArgumentNullException.ThrowIfNull(odd);
        ArgumentNullException.ThrowIfNull(singles);
        decimal spread = Spread(singles);
        decimal halves = Math.Abs(even.Final - odd.Final);
        decimal medianFinal = Percentile(singles.Select(r => r.Final), 0.5m);
        decimal medianYearly = Percentile(singles.Select(r => r.YearlyPercent), 0.5m);
        decimal medianDrawdown = Percentile(singles.Select(r => r.DrawdownPercent), 0.5m);
        decimal medianFees = Percentile(singles.Select(r => r.Fees), 0.5m);
        return
        [
            new(1, "gap between the 95th and 5th percentile single clock, USDT, at least 20 % of the median", spread, 0.20m * medianFinal, spread >= 0.20m * medianFinal),
            new(2, "gap between the even and the odd half team, USDT, under a quarter of the gap in mark 1", halves, 0.25m * spread, halves < 0.25m * spread),
            new(3, "ensemble's yearly return, %, no more than 1.0 point under the median single clock", ensemble.YearlyPercent, medianYearly - 1.0m, ensemble.YearlyPercent >= medianYearly - 1.0m),
            new(4, "ensemble's maximum drawdown, %, at or under the median single clock", ensemble.DrawdownPercent, medianDrawdown, ensemble.DrawdownPercent <= medianDrawdown),
            new(5, "ensemble's fees, USDT, no more than 1.5 times the median single clock", ensemble.Fees, 1.5m * medianFees, ensemble.Fees <= 1.5m * medianFees),
        ];
    }

    public static int Run(Dictionary<string, string> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string reports = options.GetValueOrDefault("reports") ?? throw new ArgumentException("--reports is required.");
        List<RunFigures> runs = [];
        foreach (string folder in Directory.GetDirectories(reports).Order(StringComparer.Ordinal))
        {
            string table = Path.Combine(folder, Path.GetFileName(folder) + "_USDT.csv");
            if (File.Exists(table))
            {
                runs.AddRange(ReadBatch(folder, table));
            }
        }

        RunFigures ensemble = One(runs, "ensemble", 0, 0);
        RunFigures hold = One(runs, "hold", 0, 0);
        RunFigures even = One(runs, "team", 2, 0);
        RunFigures odd = One(runs, "team", 2, 1);
        RunFigures[] singles = [.. Enumerable.Range(0, Clocks).Select(k => One(runs, "single", 0, k))];

        Console.WriteLine(Line("run", "final USDT", "yearly %", "max DD %", "fees USDT", "fills"));
        Print("ensemble (submitted)", ensemble);
        Print("hold", hold);
        Print("even half team", even);
        Print("odd half team", odd);
        foreach ((string name, decimal p) in new[] { ("singles: 5th percentile", 0.05m), ("singles: median", 0.50m), ("singles: 95th percentile", 0.95m) })
        {
            // Each column is ranked by itself, so a row here is not one clock.
            Console.WriteLine(Line(name, Text(Percentile(singles.Select(r => r.Final), p)), Text(Percentile(singles.Select(r => r.YearlyPercent), p)),
                Text(Percentile(singles.Select(r => r.DrawdownPercent), p)), Text(Percentile(singles.Select(r => r.Fees), p)),
                Text(Percentile(singles.Select(r => (decimal)r.Fills), p))));
        }

        RunFigures worst = singles.MinBy(r => r.Final)!;
        RunFigures best = singles.MaxBy(r => r.Final)!;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"worst clock {worst.Clock}: {worst.Final:0.00} USDT; best clock {best.Clock}: {best.Final:0.00} USDT; {singles.Count(r => r.Final < ensemble.Final)} of {Clocks} clocks ended below the ensemble"));
        Console.WriteLine();

        IReadOnlyList<Mark> marks = Judge(ensemble, even, odd, singles);
        foreach (Mark mark in marks)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{(mark.Passed ? "PASS" : "FAIL")} mark {mark.Number}: {mark.Text}: {mark.Measured:0.00}, limit {mark.Limit:0.00}"));
        }

        Console.WriteLine();
        Console.WriteLine("Reported, not a mark: gap between the 95th and 5th percentile of final equity, by clocks in a team");
        foreach (int teams in new[] { Clocks, 24, 7 })
        {
            RunFigures[] members = teams == Clocks ? singles : [.. Enumerable.Range(0, teams).Select(k => One(runs, "team", teams, k))];
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{Clocks / teams,3} clocks a team, {teams,3} teams: {Spread(members):0.00} USDT"));
        }

        if (options.TryGetValue("table", out string? output))
        {
            StringBuilder csv = new("Mode,Teams,Clock,FinalUsdt,YearlyPercent,MaxDrawdownPercent,FeesUsdt,Fills\n");
            foreach (RunFigures run in runs.OrderBy(r => r.Mode, StringComparer.Ordinal).ThenBy(r => r.Teams).ThenBy(r => r.Clock))
            {
                csv.Append(string.Create(CultureInfo.InvariantCulture,
                    $"{run.Mode},{run.Teams},{run.Clock},{run.Final:0.00},{run.YearlyPercent:0.0000},{run.DrawdownPercent:0.0000},{run.Fees:0.00},{run.Fills}\n"));
            }

            File.WriteAllText(output, csv.ToString());
        }

        return marks.All(m => m.Passed) ? 0 : 1;
    }

    /// <summary>Splits one line of the Engine's table, whose text columns may be quoted.</summary>
    public static IReadOnlyList<string> Fields(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        List<string> fields = [];
        StringBuilder field = new();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (quoted && i + 1 < line.Length && line[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    quoted = !quoted;
                }
            }
            else if (c == ',' && !quoted)
            {
                fields.Add(field.ToString());
                field.Clear();
            }
            else
            {
                field.Append(c);
            }
        }

        fields.Add(field.ToString());
        return fields;
    }

    /// <summary>Compound return a year, in per cent, between two account values a number of seconds apart.</summary>
    public static decimal Yearly(decimal start, decimal final, double seconds)
    {
        if (start <= 0m || final <= 0m || seconds <= 0)
        {
            throw new InvalidOperationException("A yearly return needs two positive account values and some time between them.");
        }

        return (decimal)(100 * (Math.Pow((double)(final / start), SecondsPerYear / seconds) - 1));
    }

    private static IEnumerable<RunFigures> ReadBatch(string folder, string table)
    {
        string[] lines = File.ReadAllLines(table);
        List<string> header = [.. Fields(lines[0])];
        int id = Column(header, "RunId", table);
        int parameters = Column(header, "Parameters", table);
        int failure = Column(header, "Failure", table);
        foreach (string line in lines.Skip(1).Where(l => l.Length > 0))
        {
            IReadOnlyList<string> row = Fields(line);
            if (row[failure].Length > 0)
            {
                throw new InvalidOperationException($"{row[id]} failed: {row[failure]}");
            }

            Dictionary<string, string> set = row[parameters].Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Split('=', 2)).ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.Ordinal);
            string mode = set["mode"];
            int teams = mode == "team" ? int.Parse(set["teams"], CultureInfo.InvariantCulture) : 0;
            int clock = mode is "team" or "single" ? int.Parse(set["clock"], CultureInfo.InvariantCulture) : 0;
            yield return ReadResult(Path.Combine(folder, row[id], "result.json"), mode, teams, clock);
        }
    }

    private static RunFigures ReadResult(string path, string mode, int teams, int clock)
    {
        using FileStream file = File.OpenRead(path);
        using JsonDocument document = JsonDocument.Parse(file);
        JsonElement root = document.RootElement;
        double seconds = (root.GetProperty("backtestEnd").GetInt64() - root.GetProperty("backtestStart").GetInt64()) / 1e9;
        foreach (JsonElement currency in root.GetProperty("currencies").EnumerateArray())
        {
            if (currency.GetProperty("currency").GetString() == "USDT")
            {
                decimal start = Number(currency.GetProperty("startingBalance"));
                decimal final = start + Number(currency.GetProperty("totalPnl"));
                return new RunFigures(mode, teams, clock, final, Yearly(start, final, seconds), Math.Abs(Number(currency.GetProperty("maxDrawdownPercent"))),
                    Number(currency.GetProperty("totalCommissions")), root.GetProperty("fills").GetArrayLength());
            }
        }

        throw new InvalidOperationException($"{path} has no USDT figures.");
    }

    private static RunFigures One(IEnumerable<RunFigures> runs, string mode, int teams, int clock)
    {
        RunFigures[] found = [.. runs.Where(r => r.Mode == mode && r.Teams == teams && r.Clock == clock)];
        return found.Length == 1
            ? found[0]
            : throw new InvalidOperationException($"Expected one run with mode {mode}, teams {teams}, clock {clock}, found {found.Length}. Run every batch of this market once, into an empty folder.");
    }

    private static int Column(List<string> header, string name, string table)
    {
        int at = header.IndexOf(name);
        return at >= 0 ? at : throw new InvalidOperationException($"{table} has no {name} column.");
    }

    private static void Print(string name, RunFigures run) =>
        Console.WriteLine(Line(name, Text(run.Final), Text(run.YearlyPercent), Text(run.DrawdownPercent), Text(run.Fees), Text(run.Fills)));

    private static string Line(string name, params string[] columns) => name.PadRight(26) + string.Concat(columns.Select(c => c.PadLeft(14)));

    private static string Text(decimal value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static decimal Number(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? decimal.Parse(value.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)
        : value.GetDecimal();
}
