using Bytex.Core.Model.Data;

namespace Sireadell.PokerRegret.Tool;

/// <summary>What the checker found. <see cref="Problems"/> is empty when the promise held everywhere.</summary>
/// <param name="Days">Rows read.</param>
/// <param name="Spans">Pairs of start and end day compared, times three moves.</param>
/// <param name="Problems">The first problems found, in words.</param>
/// <param name="Failures">How many there were in all.</param>
/// <param name="WorstRegret">The most any move beat the rule by, over any span.</param>
/// <param name="Bound">The square root of all squared daily regrets.</param>
/// <param name="Made">Daily returns added up: the rule's own book, then cash, BTC and ETH.</param>
public sealed record PromiseReport(
    int Days, long Spans, IReadOnlyList<string> Problems, long Failures, decimal WorstRegret, decimal Bound, IReadOnlyList<decimal> Made);

/// <summary>
/// Pass mark 1. Reads the ledger a run wrote and redoes all of its arithmetic, sharing nothing with the regret book of
/// the strategy. Then it tries every start day and every end day.
/// </summary>
public static class Promise
{
    public const decimal Tolerance = 1e-9m;
    private const int Moves = 3;
    private static readonly string[] Names = ["cash", "BTC", "ETH"];

    public static int Run(Dictionary<string, string> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        IReadOnlyList<LedgerRow> rows = Read(Program.Need(options, "log"));
        PromiseReport report = Verify(rows);
        Print($"{report.Days} days, {report.Spans} spans compared, {report.Failures} failures");
        foreach (string problem in report.Problems)
        {
            Console.WriteLine("  " + problem);
        }

        Print($"largest regret over any span {report.WorstRegret:0.0000}, bound {report.Bound:0.0000}");
        Print($"daily returns added up: rule {report.Made[0]:0.0000}, cash 0, BTC {report.Made[2]:0.0000}, ETH {report.Made[3]:0.0000}");

        bool prices = true;
        if (options.TryGetValue("catalog", out string? catalog))
        {
            IReadOnlyList<string> wrong = AgainstPrices(rows, Replay.ReadBars(catalog, Replay.Btc, 0, long.MaxValue), Replay.ReadBars(catalog, Replay.Eth, 0, long.MaxValue));
            prices = wrong.Count == 0;
            Print($"{(prices ? "PASS" : "FAIL")} the ledger's daily moves are the ones in the catalog: {wrong.Count} differ");
            foreach (string line in wrong.Take(5))
            {
                Console.WriteLine("  " + line);
            }
        }

        Print($"{(report.Failures == 0 ? "PASS" : "FAIL")} mark 1: the promise, over every pair of days and every move");
        return report.Failures == 0 && prices ? 0 : 1;
    }

    public static IReadOnlyList<LedgerRow> Read(string path)
    {
        List<LedgerRow> rows = [.. File.ReadLines(path).Select(LedgerRow.Find).OfType<LedgerRow>()];
        return rows.Count == 0
            ? throw new InvalidOperationException($"{path} holds no ledger rows. Was the run logged at level Information, with the rule regret?")
            : rows;
    }

    public static PromiseReport Verify(IReadOnlyList<LedgerRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        List<string> problems = [];
        long failures = 0;
        void Expect(bool holds, FormattableString problem)
        {
            if (!holds && ++failures <= 10)
            {
                problems.Add(FormattableString.Invariant(problem));
            }
        }

        // Row 0 of both tables is the start: nothing regretted, all cash.
        decimal[][] sum = [.. Enumerable.Range(0, Moves).Select(_ => new decimal[rows.Count + 1])];
        decimal[][] counter = [.. Enumerable.Range(0, Moves).Select(_ => new decimal[rows.Count + 1])];
        decimal[] made = new decimal[Moves + 1];
        IReadOnlyList<decimal> chosen = [1m, 0m, 0m];
        decimal squares = 0m;
        for (int t = 1; t <= rows.Count; t++)
        {
            LedgerRow row = rows[t - 1];
            Expect(t == 1 || row.Day > rows[t - 2].Day, $"day {row.Day}: not after the day before it");
            Expect(row.Moves[0] == 0m, $"day {row.Day}: cash made {row.Moves[0]}");
            decimal book = 0m;
            for (int i = 0; i < Moves; i++)
            {
                Expect(row.Played[i] == chosen[i], $"day {row.Day}: {Names[i]} was held at {row.Played[i]}, but {chosen[i]} was chosen the day before");
                Expect(row.Played[i] >= 0m, $"day {row.Day}: a share of {Names[i]} below zero");
                book += row.Played[i] * row.Moves[i];
                made[i + 1] += row.Moves[i];
            }

            Expect(Math.Abs(row.Played.Sum() - 1m) <= Tolerance, $"day {row.Day}: the shares add up to {row.Played.Sum()}");
            Expect(Math.Abs(book - row.Book) <= Tolerance, $"day {row.Day}: the book made {book}, the ledger says {row.Book}");
            made[0] += book;

            decimal total = row.Regret.Sum();
            for (int i = 0; i < Moves; i++)
            {
                decimal today = row.Moves[i] - book;
                squares += today * today;
                sum[i][t] = sum[i][t - 1] + today;
                counter[i][t] = row.Regret[i];
                Expect(row.Regret[i] >= 0m, $"day {row.Day}: the counter of {Names[i]} is below zero");
                decimal share = total == 0m ? (i == 0 ? 1m : 0m) : row.Regret[i] / total;
                Expect(Math.Abs(row.Next[i] - share) <= Tolerance, $"day {row.Day}: the next share of {Names[i]} is {row.Next[i]}, its regret asks for {share}");
            }

            Expect(Math.Abs(squares - row.SumSquares) <= Tolerance, $"day {row.Day}: squared regrets add up to {squares}, the ledger says {row.SumSquares}");
            for (int i = 0; i < Moves; i++)
            {
                decimal q = row.Regret[i];
                Expect(q * q <= squares + Tolerance, $"day {row.Day}: the counter of {Names[i]} is above its bound");
            }

            chosen = row.Next;
        }

        decimal worst = 0m;
        long spans = 0;
        for (int i = 0; i < Moves; i++)
        {
            for (int s = 0; s < rows.Count; s++)
            {
                for (int t = s + 1; t <= rows.Count; t++)
                {
                    decimal regret = sum[i][t] - sum[i][s];
                    worst = Math.Max(worst, regret);
                    spans++;
                    if (regret > counter[i][t] - counter[i][s] + Tolerance)
                    {
                        Expect(false, $"{Names[i]} beat the rule by {regret} after day {(s == 0 ? 0 : rows[s - 1].Day)} up to day {rows[t - 1].Day}; its counter grew by {counter[i][t] - counter[i][s]}");
                    }
                }
            }
        }

        return new PromiseReport(rows.Count, spans, problems, failures, worst, (decimal)Math.Sqrt((double)squares), made);
    }

    /// <summary>Rebuilds the daily closes from the candles and compares every move of the ledger with them.</summary>
    public static IReadOnlyList<string> AgainstPrices(IReadOnlyList<LedgerRow> rows, IReadOnlyList<Bar> btc, IReadOnlyList<Bar> eth)
    {
        ArgumentNullException.ThrowIfNull(rows);
        SortedDictionary<long, decimal> first = LastCloses(btc);
        SortedDictionary<long, decimal> second = LastCloses(eth);
        List<(long Day, decimal Btc, decimal Eth)> days = [];
        decimal b = 0m;
        decimal e = 0m;
        foreach (long day in first.Keys.Union(second.Keys).Order())
        {
            b = first.GetValueOrDefault(day, b);
            e = second.GetValueOrDefault(day, e);
            if (b > 0m && e > 0m)
            {
                days.Add((day, b, e));
            }
        }

        List<string> wrong = [];
        for (int i = 0; i < Math.Max(rows.Count, days.Count - 1); i++)
        {
            // The last day may be cut short by the end of the data; the strategy never saw it end.
            if (i >= rows.Count)
            {
                if (i < days.Count - 2)
                {
                    wrong.Add(FormattableString.Invariant($"day {days[i + 1].Day} is missing from the ledger"));
                }

                continue;
            }

            if (i >= days.Count - 1)
            {
                wrong.Add(FormattableString.Invariant($"day {rows[i].Day} is not in the catalog"));
                continue;
            }

            decimal x = (days[i + 1].Btc / days[i].Btc) - 1m;
            decimal y = (days[i + 1].Eth / days[i].Eth) - 1m;
            if (rows[i].Day != days[i + 1].Day || Math.Abs(rows[i].Moves[1] - x) > Tolerance || Math.Abs(rows[i].Moves[2] - y) > Tolerance)
            {
                wrong.Add(FormattableString.Invariant($"ledger day {rows[i].Day}: BTC {rows[i].Moves[1]}, ETH {rows[i].Moves[2]}; catalog day {days[i + 1].Day}: BTC {x}, ETH {y}"));
            }
        }

        return wrong;
    }

    private static SortedDictionary<long, decimal> LastCloses(IEnumerable<Bar> bars)
    {
        SortedDictionary<long, decimal> closes = [];
        foreach (Bar bar in bars)
        {
            // Stamped at its end, so the candle of 00:00 belongs to the day before.
            closes[(bar.EventTime.Value - 1) / 86_400_000_000_000L] = bar.Close.Value;
        }

        return closes;
    }

    private static void Print(FormattableString line) => Console.WriteLine(FormattableString.Invariant(line));
}
