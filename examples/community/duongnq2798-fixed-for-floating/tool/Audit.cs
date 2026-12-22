using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Core.Model.Primitives;

namespace FixedForFloating.Tool;

/// <summary>Checks a fresh result against the committed one and against the money rebuilt from its fills and the catalog.</summary>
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

    public static async Task<int> VerifyAsync(string freshPath, string committedPath, string catalogPath)
    {
        using JsonDocument freshFile = JsonDocument.Parse(await File.ReadAllBytesAsync(freshPath));
        using JsonDocument committedFile = JsonDocument.Parse(await File.ReadAllBytesAsync(committedPath));
        JsonElement fresh = freshFile.RootElement;
        int failures = 0;

        void Check(bool ok, FormattableString what)
        {
            failures += ok ? 0 : 1;
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what.ToString(CultureInfo.InvariantCulture)}");
        }

        List<string> different = Differences(fresh, committedFile.RootElement);
        Check(different.Count == 0, $"Same as the committed result, {string.Join(", ", TimeVarying)} apart. Different fields: {(different.Count == 0 ? "none" : string.Join(", ", different))}");
        Check(fresh.GetProperty("faultedStrategies").GetArrayLength() == 0 && fresh.GetProperty("liquidations").GetArrayLength() == 0, $"No faulted strategy and no liquidation");

        JsonElement usdt = fresh.GetProperty("currencies").EnumerateArray().Single();
        decimal start = Ledger.Number(usdt, "startingBalance");
        List<Fill> fills = Ledger.ReadFills(fresh);
        List<Payment> payments = Ledger.ReadPayments(fresh);
        List<(UnixNanos Time, decimal Equity)> reported = [.. fresh.GetProperty("equityCurves").GetProperty("USDT").EnumerateArray().Select(p => (Ledger.Time(p, "timestamp"), Ledger.Number(p, "equity")))];
        Ledger ledger = await Ledger.ReplayAsync(start, fills, catalogPath, reported[^1].Time);
        Curve curve = new(start, ledger.Equity);

        Check(ledger.WrongFills == 0, $"All {fills.Count} fills are at the catalog's opening price of the hour after the order was sent");
        Check(fills.TrueForAll(f => Math.Abs(f.Commission - (Math.Abs(f.Quantity) * f.Price * ChargedPerFill)) < 0.0001m), $"Every fill was charged {ChargedPerFill * 10_000m:0} bp of its value, {fills.Sum(f => f.Commission):0.00} USDT in total");
        Check(SamePayments(ledger.Payments, payments), $"The {payments.Count} funding payments are the ones the catalog's rates and closes give on the rebuilt positions, {payments.Sum(p => p.Amount):0.00} USDT in total");
        decimal gap = LargestDifference(ledger.Equity, reported);
        Check(gap < Cent, $"Equity rebuilt from fills, closes and funding rates at {reported.Count} points, largest difference {gap:0.000000} USDT, final {curve.End:0.00}");
        (decimal money, decimal share) = curve.Drawdown();
        Check(Math.Abs(money - Ledger.Number(usdt, "maxDrawdown")) < Cent, $"Maximum drawdown on the rebuilt equity: {money:0.00} USDT, {share * 100m:0.00}%");
        Check(ledger.LargestGap <= LargestGapAllowed, $"One leg never stood without the other for more than 10% of equity at the end of an hour; the most was {ledger.LargestGap * 100m:0.0}%");
        Check(ledger.ClosestToDelivery >= TimeSpan.FromDays(1), $"No dated future was held in its last day; the closest was {ledger.ClosestToDelivery.TotalDays:0.0} days before delivery");

        Console.WriteLine();
        Print($"Peak gross exposure {ledger.LargestExposure:0.00} times equity. Positions closed by reason: {Reasons(fresh)}");
        Console.WriteLine();
        Console.WriteLine("| Window | Return % | Max DD % | Sharpe | Fills | Legs USDT | Funding USDT | Costs USDT |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");
        foreach (bool development in new[] { true, false })
        {
            Curve part = curve.Part(development);
            decimal funding = ledger.Payments.Where(p => p.Time < Curve.Holdout == development).Sum(p => p.Amount);
            List<Fill> inside = [.. fills.Where(f => f.Time < Curve.Holdout == development)];
            decimal costs = inside.Sum(f => f.Commission);
            Print($"| {(development ? "development" : "holdout")} | {part.Return * 100m:0.00} | {part.Drawdown().Share * 100m:0.00} | {part.Sharpe():0.00} | {inside.Count} | {part.End - part.Start - funding + costs:0} | {funding:0} | {-costs:0} |");
        }

        Console.WriteLine();
        foreach ((int year, decimal result) in curve.Years())
        {
            Print($"{year}: {result * 100m:0.00}%");
        }

        Console.WriteLine();
        Console.WriteLine("| Coin | Opened | Closed | Contracts | Legs | Funding | Costs | Net USDT |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");
        foreach (Trade t in ledger.Trades)
        {
            Print($"| {t.Coin} | {t.Opened.ToDateTimeOffset():yyyy-MM-dd} | {t.Closed?.ToDateTimeOffset():yyyy-MM-dd} | {string.Join(" ", t.Contracts)} | {t.Legs:0} | {t.Funding:0} | {-t.Costs:0} | {t.Net:0} |");
        }

        Console.WriteLine(failures == 0 ? "\nAll checks passed." : $"\n{failures} check(s) failed.");
        return failures == 0 ? 0 : 1;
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

    private static void Print(FormattableString line) => Console.WriteLine(line.ToString(CultureInfo.InvariantCulture));
}
