using System.Globalization;
using System.Text;
using System.Text.Json;
using Bytex.Backtest;
using CascadeGuard;

namespace StressReplay;

internal static class Program
{
    private const string Usage = """
        stress-replay fetch    --catalog DIR [--symbol BTCUSDT] [--minutes 5] --from YYYY-MM-DD --to YYYY-MM-DD
        stress-replay run      --catalog DIR --output FILE.json [--document FILE.json]... [--symbol BTCUSDT] [--minutes 5] [--windows 5] [--measure-from YYYY-MM-DD]
        stress-replay grid     --catalog DIR --output FILE.json [--document FILE.json] [--symbol BTCUSDT] [--minutes 5] [--windows 5] [--measure-from YYYY-MM-DD] [--parallel N]
        stress-replay overhead --catalog DIR [--document FILE.json] [--symbol BTCUSDT] [--minutes 5] [--rounds 9]
        """;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine(Usage);
            return 1;
        }

        try
        {
            Options options = Options.Parse(args[1..]);
            switch (args[0])
            {
                case "fetch":
                    await MarketHistory.FetchAsync(options.Need("catalog"), options.Symbol, options.Minutes, Day(options.Need("from")), Day(options.Need("to"))).ConfigureAwait(false);
                    Describe(await LoadAsync(options).ConfigureAwait(false));
                    return 0;
                case "run":
                    RunAll(options, await LoadAsync(options).ConfigureAwait(false));
                    return 0;
                case "grid":
                    Grid(options, await LoadAsync(options).ConfigureAwait(false));
                    return 0;
                case "overhead":
                    Overhead(options, await LoadAsync(options).ConfigureAwait(false));
                    return 0;
                default:
                    Console.Error.WriteLine(Usage);
                    return 1;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or ArgumentException or FormatException or IOException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private static Task<MarketHistory> LoadAsync(Options options) => MarketHistory.LoadAsync(options.Need("catalog"), options.Symbol, options.Minutes);

    private static void RunAll(Options options, MarketHistory history)
    {
        DateTimeOffset from = MeasureFrom(options, history);
        DateTimeOffset to = history.Bars[^1].EventTime.ToDateTimeOffset();
        IReadOnlyList<CrashWindow> windows = Metrics.CrashWindows(history.Bars, options.Windows, from);
        DocumentReport[] reports = [.. Documents(options, history).AsParallel().AsOrdered().Select(document =>
        {
            (string off, string on) = Pair(document.Json);
            ReplayRun[] runs = [.. new[] { off, on }.AsParallel().AsOrdered().WithDegreeOfParallelism(2).Select(json => Replay.Run(json, history))];
            return new DocumentReport(
                document.Name,
                GuardWiring.HasGuard(document.Json) ? "in the document" : "added by the harness",
                Compare("whole period", null, from, to, runs[0], runs[1]),
                [.. windows.Select(w => Compare(w.Day, w.DayReturnPercent, w.Start, w.End, runs[0], runs[1]))],
                runs[1].Trips);
        })];

        StressReport report = new(Dataset(history), from, windows, reports);
        Write(options.Need("output"), report);
        Console.WriteLine(Table(report));
    }

    private static void Grid(Options options, MarketHistory history)
    {
        DateTimeOffset from = MeasureFrom(options, history);
        DateTimeOffset to = history.Bars[^1].EventTime.ToDateTimeOffset();
        IReadOnlyList<CrashWindow> windows = Metrics.CrashWindows(history.Bars, options.Windows, from);
        string json = Documents(options, history).Select(d => d.Json).First();
        if (!GuardWiring.HasGuard(json))
        {
            json = GuardWiring.Add(json, exposeSettings: true);
        }

        ReplayRun off = Replay.Run(GuardWiring.SwitchOff(json), history);
        (decimal MinSignals, decimal VolJump, decimal Percentile)[] points =
        [
            .. from minSignals in new[] { 1m, 2m, 3m }
               from volJump in new[] { 2m, 3m, 4m }
               from percentile in new[] { 80m, 90m, 95m }
               select (minSignals, volJump, percentile),
        ];
        GridRow[] rows = [.. points.AsParallel().AsOrdered().WithDegreeOfParallelism(options.Parallel).Select(point =>
        {
            ReplayRun on = Replay.Run(json, history, new Dictionary<string, decimal>(StringComparer.Ordinal)
            {
                ["minSignals"] = point.MinSignals,
                ["volJump"] = point.VolJump,
                ["fundingPercentile"] = point.Percentile,
            });
            Comparison whole = Compare("whole period", null, from, to, off, on);
            decimal[] saved = [.. windows.Select(w => Compare(w.Day, null, w.Start, w.End, off, on).DrawdownSavedPoints)];
            return new GridRow(point.MinSignals, point.VolJump, point.Percentile, whole.Trips, whole.ReturnGainedPoints, whole.DrawdownSavedPoints, saved.Average(), saved.Count(s => s > 0m), saved.Count(s => s < 0m));
        })];

        Write(options.Need("output"), new { dataset = Dataset(history), measuredFrom = from, windows, rows });
        Console.WriteLine("minSignals volJump percentile trips returnGained ddSaved meanWindowDdSaved better worse");
        foreach (GridRow r in rows)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{r.MinSignals} {r.VolJump} {r.FundingPercentile} {r.Trips} {r.ReturnGainedPoints:0.00} {r.DrawdownSavedPoints:0.00} {r.MeanWindowDrawdownSavedPoints:0.00} {r.WindowsBetter} {r.WindowsWorse}"));
        }
    }

    // The guard is present but nothing listens to it, so both runs make the same trades.
    private static void Overhead(Options options, MarketHistory history)
    {
        string plain = Documents(options, history).Select(d => d.Json).First(d => !GuardWiring.HasGuard(d));
        string observed = GuardWiring.Observe(plain);
        List<double> micros = [];
        int fills = Replay.Run(plain, history).Result.Fills.Count;
        if (fills != Replay.Run(observed, history).Result.Fills.Count)
        {
            throw new InvalidOperationException("The observing guard changed the trades, so the timing would compare two different runs.");
        }

        for (int i = 0; i < options.Rounds; i++)
        {
            TimeSpan a = Replay.Run(plain, history).Elapsed;
            TimeSpan b = Replay.Run(observed, history).Elapsed;
            micros.Add((b - a).TotalMicroseconds / history.Bars.Count);
        }

        micros.Sort();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{history.Bars.Count} bars, {fills} fills, {options.Rounds} rounds: guard and funding node add a median {micros[micros.Count / 2]:0.00} us per bar (min {micros[0]:0.00}, max {micros[^1]:0.00})"));
    }

    private static (string Off, string On) Pair(string json) =>
        GuardWiring.HasGuard(json) ? (GuardWiring.SwitchOff(json), json) : (json, GuardWiring.Add(json));

    private static IEnumerable<(string Name, string Json)> Documents(Options options, MarketHistory history)
    {
        if (options.Documents.Count == 0)
        {
            yield return ("guarded-dip-buyer", CascadeGuardPlugin.ExampleDocumentJson());
        }

        foreach (string path in options.Documents)
        {
            string json = File.ReadAllText(path);
            bool sameMarket = json.Contains(history.Instrument.Id.Value, StringComparison.Ordinal);
            yield return (Path.GetFileNameWithoutExtension(path), sameMarket ? json : GuardWiring.Retarget(json, history.Instrument.Id.Value, options.Minutes));
        }
    }

    private static Comparison Compare(string name, decimal? dayReturn, DateTimeOffset start, DateTimeOffset end, ReplayRun off, ReplayRun on)
    {
        SliceMetrics without = Metrics.Slice(off.Equity, start, end);
        SliceMetrics with = Metrics.Slice(on.Equity, start, end);
        return new Comparison(name, dayReturn, without, with, on.Trips.Count(t => t >= start && t <= end),
            FillsIn(off, start, end), FillsIn(on, start, end),
            without.MaxDrawdownPercent - with.MaxDrawdownPercent, with.ReturnPercent - without.ReturnPercent);
    }

    private static int FillsIn(ReplayRun run, DateTimeOffset start, DateTimeOffset end) =>
        run.Result.Fills.Count(f => f.EventTime.ToDateTimeOffset() >= start && f.EventTime.ToDateTimeOffset() <= end);

    private static DateTimeOffset MeasureFrom(Options options, MarketHistory history) =>
        options.Get("measure-from") is { } day ? Day(day) : history.Bars[0].EventTime.ToDateTimeOffset().AddDays(31);

    private static DatasetInfo Dataset(MarketHistory history) => new(
        history.Series.ToString(),
        history.Bars[0].EventTime.ToDateTimeOffset(),
        history.Bars[^1].EventTime.ToDateTimeOffset(),
        history.Bars.Count,
        history.Funding.Count,
        history.Checksum(),
        history.Instrument.MakerFee,
        history.Instrument.TakerFee,
        Replay.StartingBalance);

    private static void Describe(MarketHistory history)
    {
        Console.WriteLine(JsonSerializer.Serialize(Dataset(history), Json));
        long step = history.Series.Spec.IntervalNanos;
        int gaps = Enumerable.Range(1, history.Bars.Count - 1).Count(i => history.Bars[i].EventTime.Value - history.Bars[i - 1].EventTime.Value != step);
        Console.WriteLine($"gaps between bars: {gaps}");
    }

    private static void Write(string path, object report) => File.WriteAllText(path, JsonSerializer.Serialize(report, Json) + "\n");

    private static string Table(StressReport report)
    {
        StringBuilder text = new();
        foreach (DocumentReport document in report.Documents)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"\n{document.Name} (guard {document.Guard})\n");
            text.AppendLine("| Window | Market day | Return off | Return on | Drawdown off | Drawdown on | Underwater off | Underwater on | Longest off | Longest on | Trips |");
            text.AppendLine("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
            foreach (Comparison c in document.Windows.Prepend(document.Whole))
            {
                text.AppendLine(CultureInfo.InvariantCulture, $"| {c.Name} | {(c.DayReturnPercent is { } d ? d.ToString("0.0", CultureInfo.InvariantCulture) + "%" : "")} | {c.Off.ReturnPercent:0.00}% | {c.On.ReturnPercent:0.00}% | {c.Off.MaxDrawdownPercent:0.00}% | {c.On.MaxDrawdownPercent:0.00}% | {c.Off.UnderwaterPercent:0}% | {c.On.UnderwaterPercent:0}% | {c.Off.LongestUnderwaterHours:0} h | {c.On.LongestUnderwaterHours:0} h | {c.Trips} |");
            }
        }

        return text.ToString();
    }

    private static DateTimeOffset Day(string text) => new(DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    private sealed record DatasetInfo(string Series, DateTimeOffset FirstBar, DateTimeOffset LastBar, int Bars, int FundingRates, string Sha256, decimal MakerFee, decimal TakerFee, decimal StartingBalance);

    private sealed record Comparison(string Name, decimal? DayReturnPercent, SliceMetrics Off, SliceMetrics On, int Trips, int FillsOff, int FillsOn, decimal DrawdownSavedPoints, decimal ReturnGainedPoints);

    private sealed record DocumentReport(string Name, string Guard, Comparison Whole, IReadOnlyList<Comparison> Windows, IReadOnlyList<DateTimeOffset> TripTimes);

    private sealed record StressReport(DatasetInfo Dataset, DateTimeOffset MeasuredFrom, IReadOnlyList<CrashWindow> Windows, IReadOnlyList<DocumentReport> Documents);

    private sealed record GridRow(decimal MinSignals, decimal VolJump, decimal FundingPercentile, int Trips, decimal ReturnGainedPoints, decimal DrawdownSavedPoints, decimal MeanWindowDrawdownSavedPoints, int WindowsBetter, int WindowsWorse);

    private sealed class Options
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public List<string> Documents { get; } = [];

        public string Symbol => Get("symbol") ?? "BTCUSDT";

        public int Minutes => Number("minutes", 5);

        public int Windows => Number("windows", 5);

        public int Parallel => Number("parallel", Math.Max(1, Environment.ProcessorCount / 2));

        public int Rounds => Number("rounds", 9);

        public static Options Parse(string[] args)
        {
            Options options = new();
            for (int i = 0; i < args.Length; i += 2)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
                {
                    throw new ArgumentException($"Expected '--name value', found '{args[i]}'.\n{Usage}");
                }

                if (args[i] == "--document")
                {
                    options.Documents.Add(args[i + 1]);
                }
                else
                {
                    options._values[args[i][2..]] = args[i + 1];
                }
            }

            return options;
        }

        public string? Get(string name) => _values.GetValueOrDefault(name);

        public string Need(string name) => Get(name) ?? throw new ArgumentException($"--{name} is required.\n{Usage}");

        private int Number(string name, int fallback) => Get(name) is { } text ? int.Parse(text, CultureInfo.InvariantCulture) : fallback;
    }
}
