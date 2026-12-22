using System.Globalization;
using Bytex.Core.Model.Primitives;

namespace ListingFade.Tool;

/// <summary>Prints the figures quoted in the README. They are computed here, not read from the result.</summary>
public static class Report
{
    public static void Print(RunRecord run, IReadOnlyList<Trade> trades)
    {
        decimal net = run.EndingBalance - run.StartingBalance;
        List<double> percent = trades.Select(t => t.NetPercent).ToList();
        List<(string, double)> byMonth = trades.Select(t => (t.EntryMonth, t.NetPercent)).ToList();
        Dictionary<long, decimal> equity = run.Equity.ToDictionary(p => p.Time, p => p.Equity);
        List<decimal> ofEquity = trades.Select(t => 100m * t.Net / equity[t.EntryTime]).ToList();
        List<Trade> best = trades.OrderByDescending(t => t.Net).ToList();
        decimal hedgePnl = -run.Fills.Where(f => f.Market == run.Hedge).Sum(f => f.SignedQuantity * f.Price);
        decimal stopped = trades.Where(t => t.Exit == "stop").Sum(t => t.ExitNotional);
        Dictionary<string, decimal> triggers = run.Stops.ToDictionary(s => s.OrderId, s => s.Trigger, StringComparer.Ordinal);
        List<Fill> stopFills = run.Fills.Where(f => triggers.ContainsKey(f.OrderId)).ToList();
        decimal spread = run.Fills.Where(f => !triggers.ContainsKey(f.OrderId)).Sum(f => f.SignedQuantity * (f.Price - Trade.LastClose(run.Candles[f.Market], f.Time)));
        decimal turnover = run.Fills.Sum(f => Math.Abs(f.SignedQuantity) * f.Price);

        Console.WriteLine($"run              {run.RunId}");
        Line("net result", $"{net:N2} USDT, {100m * net / run.StartingBalance:F2}% of {run.StartingBalance:N0}");
        Line("drawdown, Sharpe", $"{run.ReportedDrawdownPercent:F2}% on hourly equity, {Sharpe(run):F2} on daily equity (engine: {run.ReportedSharpe:F2})");
        Line("trades", $"{trades.Count}: {trades.Count(t => t.Exit == "time")} held to term, {trades.Count(t => t.Exit == "stop")} stopped, {trades.Count(t => t.Exit == "no-data")} without data, {trades.Count(t => t.Exit == "market")} closed by the engine's limit; {100.0 * trades.Count(t => t.Net > 0m) / trades.Count:F0}% won");
        Line("net per trade", $"mean {percent.Average():F2}%, median {Median(percent):F2}%, worst {percent.Min():F1}% of the short's notional");
        Line("net by month", $"mean {MonthlyMeans(byMonth).Average():F2}% over {MonthlyMeans(byMonth).Count} entry months, t {ClusteredT(byMonth):F2}");
        Line("loss per trade", $"worst {-ofEquity.Min():F2}% of the equity at its entry, {ofEquity.Count(p => p < -1m)} of {trades.Count} trades lost more than 1%");
        Line("where from", $"shorts {trades.Sum(t => t.ShortPnl):N0}, hedge {hedgePnl:N0}, funding {run.Funding.Sum(f => f.Amount):N0}, fees {-run.Fills.Sum(f => f.Commission):N0} USDT");
        Line("concentration", $"ten best trades {best.Take(10).Sum(t => t.Net):N0} USDT, ten worst {best.TakeLast(10).Sum(t => t.Net):N0} USDT; best {best[0].Listing} {best[0].Net:N0}, worst {best[^1].Listing} {best[^1].Net:N0}");
        Line("by half-year", string.Join(", ", Halves(run).Select(h => $"{h.Name} {h.Percent:F1}%")));
        Line("stops", $"{stopFills.Count(f => f.Price > triggers[f.OrderId])} of {stopFills.Count} fills beyond the trigger; all of them 5% worse would cost {0.05m * stopped:N0} USDT more");
        Line("paid to spread", $"{spread:N0} USDT by market fills at half the candle's range, {100m * spread / turnover:F3}% of turnover");
        Line("break-even", $"{100m * net / turnover:F2}% extra cost on every fill, or stops filled {100m * net / stopped:F1}% worse; turnover {turnover:N0} USDT");
    }

    /// <summary>
    /// Pairs each listing with the average of its counterparts in the control runs, which removes what the market did
    /// in the same weeks. A listing without any counterpart is left out.
    /// </summary>
    public static void Compare(IReadOnlyList<Trade> trades, IReadOnlyList<IReadOnlyList<Trade>> controls, string names)
    {
        ILookup<string, double> counterparts = controls.SelectMany(c => c).ToLookup(t => t.Listing, t => t.NetPercent, StringComparer.Ordinal);
        List<(string Month, double Value)> pairs = trades.Where(t => counterparts.Contains(t.Listing)).Select(t => (t.EntryMonth, t.NetPercent - counterparts[t.Listing].Average())).ToList();
        Line("paired", $"minus {names}: mean {pairs.Average(p => p.Value):F2}%, median {Median(pairs.Select(p => p.Value)):F2}% of notional over {pairs.Count} listings, t {ClusteredT(pairs):F2} by entry month");
    }

    /// <summary>
    /// The t statistic of the monthly means. Shorts opened in the same month share one market, so they are not
    /// independent and counting them one by one would overstate the evidence.
    /// </summary>
    public static double ClusteredT(IEnumerable<(string Month, double Value)> values)
    {
        List<double> months = MonthlyMeans(values);
        double mean = months.Average();
        double variance = months.Sum(m => (m - mean) * (m - mean)) / (months.Count - 1);
        return mean / Math.Sqrt(variance / months.Count);
    }

    private static List<double> MonthlyMeans(IEnumerable<(string Month, double Value)> values) =>
        values.GroupBy(v => v.Month).Select(g => g.Average(v => v.Value)).ToList();

    private static double Sharpe(RunRecord run)
    {
        List<double> closes = run.Equity.GroupBy(p => (p.Time - 1) / UnixNanos.NanosPerDay).Select(g => (double)g.Last().Equity).ToList();
        List<double> returns = closes.Zip(closes.Skip(1), (a, b) => (b / a) - 1.0).ToList();
        double mean = returns.Average();
        return mean / Math.Sqrt(returns.Average(r => (r - mean) * (r - mean))) * Math.Sqrt(365.0);
    }

    private static IEnumerable<(string Name, decimal Percent)> Halves(RunRecord run)
    {
        decimal open = run.StartingBalance;
        foreach (var half in run.Equity.GroupBy(p => HalfYear(p.Time - 1)))
        {
            decimal close = half.Last().Equity;
            yield return (half.Key, 100m * ((close / open) - 1m));
            open = close;
        }
    }

    private static string HalfYear(long time)
    {
        DateTimeOffset at = new UnixNanos(time).ToDateTimeOffset();
        return $"{at.Year}H{(at.Month <= 6 ? 1 : 2)}";
    }

    private static double Median(IEnumerable<double> values)
    {
        List<double> sorted = values.Order().ToList();
        return (sorted[(sorted.Count - 1) / 2] + sorted[sorted.Count / 2]) / 2.0;
    }

    private static void Line(string name, FormattableString text) => Console.WriteLine($"{name,-16} {text.ToString(CultureInfo.InvariantCulture)}");

    private static void Line(string name, string text) => Console.WriteLine($"{name,-16} {text}");
}
