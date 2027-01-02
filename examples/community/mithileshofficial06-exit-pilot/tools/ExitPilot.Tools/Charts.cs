using System.CommandLine;
using System.Globalization;

namespace ExitPilot.Tools;

/// <summary>Draws the charts of the README from the lists and from the files that Bytex wrote.</summary>
internal static class Charts
{
    private const string Day = "2025-10-27";
    private const long SecondsPerDay = 86_400;
    private const long Hour = 3600;
    private const int EveryHours = 3;

    public static Command Command()
    {
        Option<string> run = new("--run") { Description = "Folder with the report of the main run", DefaultValueFactory = _ => $"reports/{Configs.MainName}" };
        Option<string> study = new("--study") { Description = "Results of the full study", DefaultValueFactory = _ => $"{Options.Entry}/results/study-369.csv" };
        Option<string> data = Options.Data();
        Option<string> folder = new("--out") { Description = "Folder for the charts", DefaultValueFactory = _ => $"{Options.Entry}/charts" };
        Command command = new("charts", "Draw the charts of the README from the results.") { run, study, data, folder };
        command.SetAction(parse =>
        {
            string output = parse.GetValue(folder)!;
            PayoutLineChart($"{output}/payout-line.svg");
            AccountChart(parse.GetValue(run)!, parse.GetValue(data)!, $"{output}/account.svg");
            StudyChart(parse.GetValue(study)!, $"{output}/study.svg");
            Console.WriteLine($"Three charts written to {output}.");
        });
        return command;
    }

    private static void PayoutLineChart(string path)
    {
        IReadOnlyList<LineReading> line = Lists.ReadLine(Options.List("payout-line.csv"));
        List<ExitEntry> block = [.. Lists.ReadExits(Options.List("exits.csv")).Where(e => e.Day == Day)];
        PayoutLine real = new(line, long.MaxValue);
        List<(int Validator, long Paid)> paid = [.. block.Select(e => (e.Validator, (long)real.Passes(e.Validator).First(p => p >= e.Unlock))).OrderBy(p => p.Item2)];
        long asked = block[0].Asked;
        long unlock = block[0].Unlock;
        long first = paid[0].Paid;
        List<(int Validator, long Paid)> early = [.. paid.Where(p => p.Paid < first + SecondsPerDay)];
        List<(int Validator, long Paid)> late = [.. paid.Where(p => p.Paid >= first + SecondsPerDay)];

        long from = Configs.Seconds("2025-12-01T00:00:00Z");
        long to = Configs.Seconds("2025-12-21T00:00:00Z");
        Picture picture = new(
            string.Create(CultureInfo.InvariantCulture, $"Same second out, {(late[0].Paid - first) / (double)SecondsPerDay:0.0} days apart when paid"),
            $"16 validators left on 27 October 2025. The line shows which validator number Ethereum was paying, round after round.", from, to, 0, 2_400_000);
        picture.Values([(0, "0"), (500_000, "500,000"), (1_000_000, "1,000,000"), (1_500_000, "1,500,000"), (2_000_000, "2,000,000")]);
        picture.Days(Enumerable.Range(0, 7).Select(i => from + (i * 3 * SecondsPerDay)).Select(t => (t, DayName(t))));
        picture.Moment(unlock, "ETH unlocks");
        List<(long, double)> lap = [];
        foreach (LineReading reading in line.Where(r => r.Time >= from && r.Time <= to))
        {
            if (lap.Count > 0 && reading.Last < lap[^1].Item2 - 300_000)
            {
                picture.Line(lap, Picture.Blue);
                lap = [];
            }

            lap.Add((reading.Time, reading.Last));
        }

        picture.Line(lap, Picture.Blue);
        paid.ForEach(p => picture.Dot(p.Paid, p.Validator, Picture.Orange, 5));
        picture.Legend((Picture.Blue, "Payout line (validator number)"), (Picture.Orange, "The 16 validators are paid"));
        picture.Note(early[^1].Paid, early[^1].Validator, string.Create(CultureInfo.InvariantCulture, $"{early.Count} paid after {(first - asked) / (double)SecondsPerDay:0.0} days"), right: 12, down: 18);
        picture.Note(late[0].Paid, late[0].Validator, string.Create(CultureInfo.InvariantCulture, $"{late.Count} paid after {(late[0].Paid - asked) / (double)SecondsPerDay:0.0} days"), right: -12, down: 4, anchor: "end");
        picture.Save(path);
    }

    private static void AccountChart(string run, string data, string path)
    {
        List<(long Time, double Value)> account = [.. File.ReadLines($"{run}/equity_USDT.csv").Skip(1).Select(l => l.Split(','))
            .Select(c => (Configs.Seconds(c[0]), (double)Lists.Number(c[1]))).Where(p => p.Item1 % (EveryHours * Hour) == 0)];
        double start = account[0].Value;
        Dictionary<long, double> price = Downloads.Files("main").Where(f => f.File.StartsWith("minute/spot", StringComparison.Ordinal))
            .SelectMany(f => Prices.Candles(Path.Combine(data, f.File))).Where(c => (c.Start + 60) % (EveryHours * Hour) == 0).ToDictionary(c => c.Start + 60, c => (double)c.Close);
        List<(long Asked, double Price, long Sold, double Sale)> exits = [.. Lists.Rows($"{run}/receipts.csv", Receipt.Header)
            .Select(c => (Seconds(c[2]), (double)Lists.Number(c[3]), Seconds(c[9]), (double)(Lists.Number(c[20]) - Lists.Number(c[4]))))];
        List<(long, double)> without = [.. account.Select(p => (p.Time, exits.Where(e => e.Asked <= p.Time).Sum(e => e.Sold <= p.Time ? e.Sale : 32 * (price[p.Time] - e.Price))))];

        Picture picture = new(
            "100 validators, one shared wallet",
            "Change of the account since the start in USDT, every three hours, 24 July to 20 December 2025",
            account[0].Time, account[^1].Time, -2_500_000, 1_500_000);
        picture.Values([(-2_000_000, "-2.0M"), (-1_000_000, "-1.0M"), (0, "0"), (1_000_000, "+1.0M")]);
        picture.Days(new[] { "2025-08-01", "2025-09-01", "2025-10-01", "2025-11-01", "2025-12-01" }.Select(d => Configs.Seconds(d + "T00:00:00Z")).Select(t => (t, DayName(t))));
        picture.Line(without, Picture.Orange);
        picture.Line([.. account.Select(p => (p.Time, p.Value - start))], Picture.Blue);
        picture.Legend((Picture.Blue, "With ExitPilot"), (Picture.Orange, "The same ETH without protection"));
        picture.Note(account[^1].Time, 0, string.Create(CultureInfo.InvariantCulture, $"{account[^1].Value - start:+#,0;-#,0}"), right: 0, down: -10, anchor: "end");
        picture.Note(without[^1].Item1, without[^1].Item2, string.Create(CultureInfo.InvariantCulture, $"{without[^1].Item2:+#,0;-#,0}"), right: 0, down: -10, anchor: "end");
        picture.Save(path);
    }

    private static void StudyChart(string study, string path)
    {
        string[] header = File.ReadLines(study).First().Split(',');
        int asked = Array.IndexOf(header, "asked_utc");
        int promised = Array.IndexOf(header, "promised");
        int percent = Array.IndexOf(header, "difference_percent");
        int without = Array.IndexOf(header, "without_protection");
        List<string[]> rows = [.. File.ReadLines(study).Skip(1).Select(l => l.Split(','))];
        long from = Configs.Seconds("2023-05-01T00:00:00Z");
        long to = Configs.Seconds("2026-12-31T00:00:00Z");
        Picture picture = new(
            $"{rows.Count} real validators, May 2023 to November 2026",
            "What the owner got, compared with the price on the day of the exit. Each dot is one validator.", from, to, -45, 47);
        picture.Values([(-40, "-40%"), (-20, "-20%"), (0, "0%"), (20, "+20%"), (40, "+40%")]);
        picture.Days(new[] { "2023-07-01", "2024-01-01", "2024-07-01", "2025-01-01", "2025-07-01", "2026-01-01", "2026-07-01" }.Select(d => Configs.Seconds(d + "T00:00:00Z"))
            .Select(t => (t, DateTimeOffset.FromUnixTimeSeconds(t).ToString("MMM yyyy", CultureInfo.InvariantCulture))));
        rows.ForEach(r => picture.Dot(Seconds(r[asked]), (double)(100m * ((Lists.Number(r[without]) / Lists.Number(r[promised])) - 1m)), Picture.Orange, 4));
        rows.ForEach(r => picture.Dot(Seconds(r[asked]), (double)Lists.Number(r[percent]), Picture.Blue, 4));
        picture.Legend((Picture.Blue, "With ExitPilot"), (Picture.Orange, "The same ETH without protection"));
        picture.Save(path);
    }

    private static long Seconds(string utc) => Configs.Seconds(utc.Replace(' ', 'T') + "Z");

    private static string DayName(long time) => DateTimeOffset.FromUnixTimeSeconds(time).ToString("d MMM", CultureInfo.InvariantCulture);
}
