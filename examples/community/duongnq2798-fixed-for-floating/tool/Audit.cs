using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Core.Model.Primitives;

namespace FixedForFloating.Tool;

/// <summary>
/// Checks the frozen files, then a fresh result against the committed one and against the money rebuilt from its fills
/// and the catalog.
/// </summary>
internal static class Audit
{
    private const decimal ChargedPerFill = 0.001m;

    /// <summary>One hourly clip is the most that may stand unhedged.</summary>
    private const decimal LargestGapAllowed = 0.1m;

    /// <summary>The engine rounds each payment to eight decimals; the rebuild does not.</summary>
    private const decimal Cent = 0.01m;

    /// <summary>The fields that hold the wall clock of the run. Everything else must be equal.</summary>
    private static readonly string[] TimeVarying = ["runStarted", "runFinished", "elapsedSeconds"];

    /// <summary>Binary floating point, compared to ten decimals so that another processor's last bit is not a difference.</summary>
    private static readonly string[] Ratios = ["sharpeRatio", "sortinoRatio"];

    public static async Task<int> VerifyAsync(string entry, string freshPath, string committedPath, string catalogPath, TextWriter output)
    {
        Checks checks = new(output);
        Freeze.Check(entry, checks);

        using JsonDocument freshFile = JsonDocument.Parse(await File.ReadAllBytesAsync(freshPath));
        using JsonDocument committedFile = JsonDocument.Parse(await File.ReadAllBytesAsync(committedPath));
        JsonElement fresh = freshFile.RootElement;
        List<string> different = Differences(fresh, committedFile.RootElement);
        checks.Add(different.Count == 0, $"Same as the committed result, {string.Join(", ", TimeVarying)} apart. Different fields: {(different.Count == 0 ? "none" : string.Join(", ", different))}");
        checks.Add(fresh.GetProperty("faultedStrategies").GetArrayLength() == 0 && fresh.GetProperty("liquidations").GetArrayLength() == 0, $"No faulted strategy and no liquidation");

        JsonElement usdt = fresh.GetProperty("currencies").EnumerateArray().Single();
        decimal start = Ledger.Number(usdt, "startingBalance");
        List<Fill> fills = Ledger.ReadFills(fresh);
        List<Payment> payments = Ledger.ReadPayments(fresh);
        List<(UnixNanos Time, decimal Equity)> reported = Ledger.ReadEquity(fresh);
        Ledger ledger = await Ledger.ReplayAsync(start, fills, catalogPath, reported[^1].Time);
        Curve curve = new(start, ledger.Equity);

        checks.Add(ledger.WrongFills == 0, $"All {fills.Count} fills are at the catalog's opening price of the hour after the order was sent");
        checks.Add(fills.TrueForAll(f => Math.Abs(f.Commission - (Math.Abs(f.Quantity) * f.Price * ChargedPerFill)) < 0.0001m), $"Every fill was charged {ChargedPerFill * 10_000m:0} bp of its value, {fills.Sum(f => f.Commission):0.00} USDT in total");
        checks.Add(SamePayments(ledger.Payments, payments), $"The {payments.Count} funding payments are the ones the catalog's rates and closes give on the rebuilt positions, {payments.Sum(p => p.Amount):0.00} USDT in total");
        decimal gap = LargestDifference(ledger.Equity, reported);
        checks.Add(gap < Cent, $"Equity rebuilt from fills, closes and funding rates at {reported.Count} points, largest difference {gap:0.000000} USDT, final {curve.End:0.00}");
        (decimal money, decimal share) = curve.Drawdown();
        checks.Add(Math.Abs(money - Ledger.Number(usdt, "maxDrawdown")) < Cent, $"Maximum drawdown on the rebuilt equity: {money:0.00} USDT, {share * 100m:0.00}%");
        checks.Add(ledger.LargestGap <= LargestGapAllowed, $"One leg never stood without the other for more than 10% of equity at the end of an hour; the most was {ledger.LargestGap * 100m:0.0}%");
        checks.Add(ledger.ClosestToDelivery >= TimeSpan.FromDays(1), $"No dated future was held in its last day; the closest was {ledger.ClosestToDelivery.TotalDays:0.0} days before delivery");

        checks.Print($"");
        checks.Print($"Peak gross exposure {ledger.LargestExposure:0.00} times equity. Positions closed by reason: {Reasons(fresh)}");
        PrintWindows(curve, fills, ledger.Payments, checks);
        checks.Print($"");
        foreach ((int year, decimal result) in curve.Years())
        {
            checks.Print($"{year}: {result * 100m:0.00}%");
        }

        checks.Print($"");
        checks.Print($"| Coin | Opened | Closed | Contracts | Legs | Funding | Costs | Net USDT |");
        checks.Print($"|---|---|---|---|---|---|---|---|");
        foreach (Trade t in ledger.Trades)
        {
            checks.Print($"| {t.Coin} | {t.Opened.ToDateTimeOffset():yyyy-MM-dd} | {t.Closed?.ToDateTimeOffset():yyyy-MM-dd} | {string.Join(" ", t.Contracts)} | {t.Legs:0} | {t.Funding:0} | {-t.Costs:0} | {t.Net:0} |");
        }

        return checks.Finish();
    }

    /// <summary>Where the money came from in each window, as in the first table of the README.</summary>
    public static void PrintWindows(Curve whole, List<Fill> fills, List<Payment> payments, Checks checks)
    {
        checks.Print($"");
        checks.Print($"| % of equity at the start of the window | Price legs | Funding | Costs | Return | Max drawdown, % of peak | Sharpe | Fills |");
        checks.Print($"|---|---|---|---|---|---|---|---|");
        Row("development", whole.Part(development: true), time => time < Curve.Holdout);
        Row("holdout", whole.Part(development: false), time => time >= Curve.Holdout);
        Row("whole run", whole, _ => true);

        void Row(string name, Curve part, Func<UnixNanos, bool> inside)
        {
            List<Fill> traded = [.. fills.Where(f => inside(f.Time))];
            decimal funding = Share(payments.Where(p => inside(p.Time)).Sum(p => p.Amount));
            decimal costs = Share(traded.Sum(f => f.Commission));
            decimal total = part.Return * 100m;
            checks.Print($"| {name} | {total - funding + costs:+0.00;-0.00} | {funding:+0.00;-0.00} | {-costs:+0.00;-0.00} | {total:+0.00;-0.00} | {part.Drawdown().Share * 100m:0.00} | {part.Sharpe():0.00} | {traded.Count} |");

            decimal Share(decimal money) => money / part.Start * 100m;
        }
    }

    private static bool SamePayments(List<Payment> rebuilt, List<Payment> reported)
    {
        Dictionary<(string, UnixNanos), Payment> rows = reported.ToDictionary(p => (p.Symbol, p.Time));
        return rebuilt.Count == rows.Count && rebuilt.TrueForAll(p => rows.TryGetValue((p.Symbol, p.Time), out Payment? row)
            && row.Rate == p.Rate && row.Quantity == p.Quantity && row.Price == p.Price && Math.Abs(row.Amount - p.Amount) < 0.00001m);
    }

    /// <summary>Each reported point against the rebuilt equity of the last hour closed by then.</summary>
    private static decimal LargestDifference(IReadOnlyList<(UnixNanos Time, decimal Equity)> rebuilt, List<(UnixNanos Time, decimal Equity)> reported)
    {
        decimal largest = 0m;
        int next = 0;
        foreach ((UnixNanos time, decimal equity) in reported)
        {
            while (next < rebuilt.Count && rebuilt[next].Time <= time)
            {
                next++;
            }

            largest = next == 0 ? largest : Math.Max(largest, Math.Abs(equity - rebuilt[next - 1].Equity));
        }

        return largest;
    }

    /// <summary>Why positions were closed. A contract left in a roll has no exit reason and shows its order type instead.</summary>
    private static string Reasons(JsonElement result) =>
        string.Join(", ", result.GetProperty("positions").EnumerateArray()
            .Select(row => row.TryGetProperty("exitReason", out JsonElement reason) ? reason.GetString()! : "still open")
            .GroupBy(reason => reason == "markettolimit" ? "roll" : reason).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group => $"{group.Key} {group.Count()}"));

    private static List<string> Differences(JsonElement fresh, JsonElement committed) =>
        [.. fresh.EnumerateObject().Concat(committed.EnumerateObject()).Select(field => field.Name).Distinct().Except(TimeVarying)
            .Where(name => !fresh.TryGetProperty(name, out JsonElement a) || !committed.TryGetProperty(name, out JsonElement b)
                || !(name == "currencies" ? JsonNode.DeepEquals(Rounded(a), Rounded(b)) : JsonElement.DeepEquals(a, b)))];

    private static JsonArray Rounded(JsonElement currencies)
    {
        JsonArray rows = JsonArray.Create(currencies)!;
        foreach (JsonNode? row in rows)
        {
            foreach (string ratio in Ratios)
            {
                row![ratio] = Math.Round(row[ratio]!.GetValue<double>(), 10);
            }
        }

        return rows;
    }
}
