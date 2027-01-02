using System.Globalization;

namespace Sireadell.PokerRegret.Tool;

/// <summary>
/// Replays one saved result from its fills and the catalog's candles, without the Engine's accounting. It prints PASS
/// or FAIL for the equity curve and the fill prices, and then the figures the README reports.
/// </summary>
internal static class Check
{
    public static int Run(Dictionary<string, string> options)
    {
        Replay run = Replay.Load(Program.Need(options, "result"), Program.Need(options, "catalog"));
        decimal gap = 0m;
        int compared = 0;
        foreach (Point point in run.Points)
        {
            if (run.EngineCurve.TryGetValue(point.At, out decimal engine))
            {
                gap = Math.Max(gap, Math.Abs(engine - point.Equity));
                compared++;
            }
        }

        // The Engine rounds each fee to the currency's own precision, so a cent is allowed over the whole run.
        bool curveOk = compared > 0 && gap <= 0.01m;
        bool fillsOk = run.FillsInside == run.Fills.Count;
        Print($"candle times {run.Points.Count}, fills {run.Fills.Count}, replayed end equity {run.Points[^1].Equity:0.00} USDT");
        Print($"{(curveOk ? "PASS" : "FAIL")} equity curve: {compared} points compared, largest gap {gap:0.########} USDT");
        Print($"{(fillsOk ? "PASS" : "FAIL")} fills inside their candle: {run.FillsInside} of {run.Fills.Count}");

        Performance whole = Performance.Of(run.StartCash, run.Points.Select(p => p.Equity));
        Print($"return {whole.ReturnPercent:0.00} %, max drawdown {whole.DrawdownPercent:0.00} %, return / drawdown {(whole.Ratio is { } r ? r.ToString("0.000", CultureInfo.InvariantCulture) : "none")}");
        Print($"fees {run.Points[^1].FeesSoFar:0.00} USDT, {FeesPerYear(run):0.000} % of average equity a year; stop fills {run.Fills.Count(f => f.Stop)}");
        Print($"average share of equity: mixBtc {run.Points.Average(p => p.BtcShare):0.0000}, mixEth {run.Points.Average(p => p.EthShare):0.0000}");

        if (options.TryGetValue("log", out string? log))
        {
            decimal most = options.TryGetValue("max-invested", out string? text) ? decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) : 0.60m;
            decimal book = 1m;
            foreach (LedgerRow row in Promise.Read(log))
            {
                book *= 1m + (most * row.Book);
            }

            decimal fees = 100m * run.Points[^1].FeesSoFar / run.StartCash;
            Print($"the rule's own book at {most:0.00} of equity: {100m * (book - 1m):0.00} %. The account made {whole.ReturnPercent:0.00} %, after fees of {fees:0.00} % of the starting cash. The rest of the gap is the band, the stops, the cool-off and the brake");
        }

        Print($"year  return %  max drawdown %  fills  fees USDT");
        int from = 0;
        while (from < run.Points.Count)
        {
            int year = Year(run.Points[from].At);
            int to = from;
            while (to < run.Points.Count && Year(run.Points[to].At) == year)
            {
                to++;
            }

            Performance p = Performance.Of(from == 0 ? run.StartCash : run.Points[from - 1].Equity, run.Points.Skip(from).Take(to - from).Select(q => q.Equity));
            decimal paid = run.Points[to - 1].FeesSoFar - (from == 0 ? 0m : run.Points[from - 1].FeesSoFar);
            int fills = run.Fills.Count(f => f.At >= run.Points[from].At && f.At <= run.Points[to - 1].At);
            Print($"{year}  {p.ReturnPercent,8:0.00}  {p.DrawdownPercent,14:0.00}  {fills,5}  {paid,9:0.00}");
            from = to;
        }

        return curveOk && fillsOk ? 0 : 1;
    }

    /// <summary>Pass mark 5: fees as a share of average equity, a year.</summary>
    public static decimal FeesPerYear(Replay run)
    {
        decimal years = (run.Points[^1].At - run.Points[0].At) / (365.25m * 86_400_000_000_000m);
        return 100m * run.Points[^1].FeesSoFar / run.Points.Average(p => p.Equity) / years;
    }

    /// <summary>A candle is stamped at its end, so the one stamped at midnight on 1 January belongs to the year before.</summary>
    private static int Year(long at) => DateTimeOffset.FromUnixTimeMilliseconds((at / 1_000_000L) - 1).UtcDateTime.Year;

    private static void Print(FormattableString line) => Console.WriteLine(FormattableString.Invariant(line));
}
