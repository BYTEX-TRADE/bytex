using System.Globalization;
using Bytex.Core.Model.Data;

namespace Sireadell.OverdueTrade.Tool;

/// <summary>
/// Replays one saved result from its fills and the catalog's candles, without the Engine's accounting. It prints PASS
/// or FAIL for two things, the equity curve and the fill prices, and then the figures the README reports.
/// </summary>
internal static class Check
{
    public static int Run(Dictionary<string, string> options)
    {
        Replay run = Replay.Load(Program.Need(options, "result"), Program.Need(options, "catalog"), Program.Need(options, "candle-series"));
        decimal stop = Program.Decimal(options, "stop", 0.08m);
        decimal target = Program.Decimal(options, "target", 0.16m);

        decimal cash = run.StartCash;
        decimal coin = 0m;
        decimal fees = 0m;
        decimal exposure = 0m;
        decimal gap = 0m;
        int compared = 0;
        int inside = 0;
        int next = 0;
        List<decimal> equity = new(run.Bars.Count);
        List<decimal> feesPaid = new(run.Bars.Count);
        foreach (Bar bar in run.Bars)
        {
            while (next < run.Fills.Count && run.Fills[next].At <= bar.EventTime.Value)
            {
                SavedFill fill = run.Fills[next++];
                decimal signed = fill.Buy ? fill.Quantity : -fill.Quantity;
                coin += signed;
                cash -= (signed * fill.Price) + fill.Fee;
                fees += fill.Fee;
                if (fill.At == bar.EventTime.Value && fill.Price >= bar.Low.Value && fill.Price <= bar.High.Value)
                {
                    inside++;
                }
            }

            decimal value = cash + (coin * bar.Close.Value);
            equity.Add(value);
            feesPaid.Add(fees);
            exposure += coin * bar.Close.Value / value;
            if (run.EngineCurve.TryGetValue(bar.EventTime.Value, out decimal engine))
            {
                gap = Math.Max(gap, Math.Abs(engine - value));
                compared++;
            }
        }

        exposure /= run.Bars.Count;
        bool curveOk = compared > 0 && gap <= 0.01m;
        bool fillsOk = inside == run.Fills.Count;
        Print($"candles {run.Bars.Count}, fills {run.Fills.Count}, replayed end equity {equity[^1]:0.00} USDT");
        Print($"{(curveOk ? "PASS" : "FAIL")} equity curve: {compared} points compared, largest gap {gap:0.########} USDT");
        Print($"{(fillsOk ? "PASS" : "FAIL")} fills inside their candle: {inside} of {run.Fills.Count}");

        int closed = run.Trips.Count(t => t.ExitAt is not null);
        string reasons = string.Join(", ", new[] { "stop", "target", "clock" }.Select(r => $"{r} {run.Trips.Count(t => t.Reason == r)}"));
        Print($"trades closed {closed} ({reasons}), still open {run.Trips.Count - closed}, fees {fees:0.00} USDT, average exposure {100m * exposure:0.0} %");

        Average used = Average.Of([.. run.Trips.Select(t => Measures.MovementUsed(t, run.Bars, stop, target)).OfType<decimal>().Select(v => (double)v)]);
        Print($"movement used by closed trades, last leg to the exit price included: mean {used.Mean:0.000} budgets (95 % {used.Low:0.000} to {used.High:0.000}, {used.Count} trades)");

        Row("this run", Performance.Of(run.StartCash, equity));
        Row($"control C, always {100m * exposure:0.0} % in the coin, no fees", Performance.Of(run.StartCash, ConstantHolding(run, exposure)));

        Print($"year  return %  max drawdown %  trades closed  fees USDT");
        int from = 0;
        while (from < run.Bars.Count)
        {
            int year = Year(run.Bars[from]);
            int to = from;
            while (to < run.Bars.Count && Year(run.Bars[to]) == year)
            {
                to++;
            }

            Performance p = Performance.Of(from == 0 ? run.StartCash : equity[from - 1], equity.Skip(from).Take(to - from));
            decimal paid = feesPaid[to - 1] - (from == 0 ? 0m : feesPaid[from - 1]);
            long first = run.Bars[from].EventTime.Value;
            long last = run.Bars[to - 1].EventTime.Value;
            int trades = run.Trips.Count(t => t.ExitAt >= first && t.ExitAt <= last);
            Print($"{year}  {p.ReturnPercent,8:0.00}  {p.DrawdownPercent,14:0.00}  {trades,13}  {paid,9:0.00}");
            from = to;
        }

        return curveOk && fillsOk ? 0 : 1;
    }

    /// <summary>The same share of the account in the coin at every candle, bought and rebalanced for nothing: a generous control.</summary>
    private static IEnumerable<decimal> ConstantHolding(Replay run, decimal share)
    {
        decimal value = run.StartCash;
        decimal before = run.Bars[0].Close.Value;
        foreach (Bar bar in run.Bars)
        {
            value *= 1m + (share * ((bar.Close.Value / before) - 1m));
            before = bar.Close.Value;
            yield return value;
        }
    }

    /// <summary>A candle is stamped at its end, so the one stamped at midnight on 1 January belongs to the year before.</summary>
    private static int Year(Bar bar) => bar.EventTime.ToDateTimeOffset().UtcDateTime.AddTicks(-1).Year;

    private static void Row(string name, Performance p) =>
        Print($"{name}: return {p.ReturnPercent:0.00} %, max drawdown {p.DrawdownPercent:0.00} %, return / drawdown {(p.Ratio is { } r ? r.ToString("0.000", CultureInfo.InvariantCulture) : "none")}");

    private static void Print(FormattableString line) => Console.WriteLine(FormattableString.Invariant(line));
}
