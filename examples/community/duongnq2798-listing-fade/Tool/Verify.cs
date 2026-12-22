using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace ListingFade.Tool;

/// <summary>Checks a fresh result against the committed one, and against a replay of its fills on the prepared candles and rates.</summary>
public static class Verify
{
    /// <summary>The only fields that depend on when and where a run happened.</summary>
    private static readonly string[] TimeVarying = ["runStarted", "runFinished", "elapsedSeconds"];

    private const decimal MoneyTolerance = 0.01m;

    public static async Task<int> RunAsync(Options options)
    {
        string? name = options.Find("run");
        string reports = options.Get("reports", "reports");
        string config = name is null ? $"{Program.EntryRoot}/backtest.json" : ConfigOf(name);
        string fresh = ResultOf(reports, name ?? "holdout");
        RunRecord run = await RunRecord.LoadAsync(config, fresh);

        Checks checks = new();
        if (name is null)
        {
            checks.Add($"same as the committed result.json, ignoring {string.Join(", ", TimeVarying)}", SameResult(fresh, $"{Program.EntryRoot}/result.json"));
        }

        IReadOnlyList<Trade> trades = Trade.From(run);
        ReplayAccount(run, checks);
        CheckDecisions(run, trades, checks);
        Report.Print(run, trades);
        if (options.Find("against") is { } controls)
        {
            List<IReadOnlyList<Trade>> others = [];
            foreach (string control in controls.Split(','))
            {
                others.Add(Trade.From(await RunRecord.LoadAsync(ConfigOf(control), ResultOf(reports, control))));
            }

            Report.Compare(trades, others, controls);
        }

        Console.WriteLine(checks.Failed == 0 ? "VERIFIED" : $"{checks.Failed} CHECKS FAILED");
        return checks.Failed == 0 ? 0 : 1;
    }

    private static string ConfigOf(string name) => $"{Program.DataRoot}/{name}.json";

    private static string ResultOf(string reports, string name) => $"{reports}/listing-fade-{name}/result.json";

    private static bool SameResult(string fresh, string committed) => JsonNode.DeepEquals(Load(fresh), Load(committed));

    private static JsonNode Load(string path)
    {
        JsonObject result = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        foreach (string name in TimeVarying)
        {
            result.Remove(name);
        }

        return result;
    }

    /// <summary>
    /// Rebuilds cash, positions and equity hour by hour. Nothing is taken from the engine but the fills: the funding
    /// due comes from the catalog's rates and the positions held, and must match the engine's rows one for one.
    /// </summary>
    private static void ReplayAccount(RunRecord run, Checks checks)
    {
        Dictionary<string, decimal> held = new(StringComparer.Ordinal);
        Dictionary<string, decimal> last = new(StringComparer.Ordinal);
        ILookup<long, Fill> fills = run.Fills.ToLookup(f => f.Time);
        ILookup<long, (string Market, decimal Rate)> rates = run.Rates.SelectMany(p => p.Value.Select(r => (r.Time, p.Key, r.Rate))).ToLookup(r => r.Time, r => (r.Key, r.Rate));
        ILookup<long, (string Market, decimal Close)> closes = run.Candles.SelectMany(p => p.Value.Select(c => (c.Key, Market: p.Key, c.Value.Close.Value))).ToLookup(c => c.Key, c => (c.Market, c.Value));
        Dictionary<(string, long), decimal> reported = run.Funding.ToDictionary(f => (f.Market, f.Time), f => f.Amount);

        decimal cash = run.StartingBalance;
        decimal worstEquityGap = 0m;
        decimal worstFundingGap = 0m;
        decimal peak = 0m;
        decimal drawdown = 0m;
        decimal exposure = 0m;
        int payments = 0;
        foreach ((long time, decimal equity) in run.Equity)
        {
            foreach ((string market, decimal rate) in rates[time])
            {
                if (held.GetValueOrDefault(market) is not 0m and decimal quantity && rate != 0m)
                {
                    // A long pays a positive rate and a short receives it, on the last price before the settlement.
                    decimal due = -quantity * last[market] * rate;
                    worstFundingGap = Math.Max(worstFundingGap, Math.Abs(due - reported.GetValueOrDefault((market, time), decimal.MaxValue / 4)));
                    cash += due;
                    payments++;
                }
            }

            foreach ((string market, decimal close) in closes[time])
            {
                last[market] = close;
            }

            foreach (Fill fill in fills[time])
            {
                cash -= (fill.SignedQuantity * fill.Price) + (Math.Abs(fill.SignedQuantity) * fill.Price * run.TakerFee);
                held[fill.Market] = held.GetValueOrDefault(fill.Market) + fill.SignedQuantity;
            }

            decimal replayed = cash + held.Where(p => p.Value != 0m).Sum(p => p.Value * last[p.Key]);
            worstEquityGap = Math.Max(worstEquityGap, Math.Abs(replayed - equity));
            peak = Math.Max(peak, replayed);
            drawdown = Math.Max(drawdown, 1m - (replayed / peak));
            exposure = Math.Max(exposure, held.Where(p => p.Value != 0m).Sum(p => Math.Abs(p.Value) * last[p.Key]) / replayed);
        }

        checks.Add($"funding: {payments} payments rebuilt from published rates match the {run.Funding.Count} reported", payments == run.Funding.Count && worstFundingGap < MoneyTolerance);
        checks.Add($"equity: {run.Equity.Count} hourly points rebuilt from fills, fees and funding, largest gap {Usdt(worstEquityGap)}", worstEquityGap < MoneyTolerance);
        checks.Add($"final balance {Usdt(cash)} against {Usdt(run.EndingBalance)} reported", Math.Abs(cash - run.EndingBalance) < MoneyTolerance);
        checks.Add($"maximum drawdown {100m * drawdown:F2}% against {run.ReportedDrawdownPercent:F2}% reported", Math.Abs((100m * drawdown) - run.ReportedDrawdownPercent) < MoneyTolerance);
        checks.Add("every position is closed at the end", held.Values.All(q => q == 0m));
        checks.Add($"gross exposure peaks at {100m * exposure:F1}% of equity, under the engine's 60% limit", exposure < 0.6m);
    }

    private static void CheckDecisions(RunRecord run, IReadOnlyList<Trade> trades, Checks checks)
    {
        ListingFadeConfig rules = run.Strategy;
        ILookup<string, Fill> fills = run.Fills.ToLookup(f => f.Market);
        ILookup<string, StopOrder> stops = run.Stops.ToLookup(s => s.Market);
        Dictionary<long, decimal> equity = run.Equity.ToDictionary(p => p.Time, p => p.Equity);
        int late = 0, mispriced = 0, unprotected = 0, missedStops = 0, overstayed = 0;
        decimal largest = 0m;
        foreach (Trade trade in trades)
        {
            SortedList<long, Bar> candles = run.Candles[trade.Market];
            Fill entry = fills[trade.Market].First();
            Bar at = candles[entry.Time];
            decimal tick = Tick(at);
            UnixNanos due = ListingFadeRules.EntryDue(candles.Values[0].EventTime, rules.WaitDays);
            late += entry.Time < due.Value || entry.Time >= due.Value + UnixNanos.NanosPerDay ? 1 : 0;
            mispriced += Math.Abs(entry.Price - HalfRange(at.Close.Value, at.Low.Value)) > tick ? 1 : 0;
            largest = Math.Max(largest, -entry.SignedQuantity * entry.Price * rules.StopFraction / equity[entry.Time]);

            StopOrder? stop = stops[trade.Market].SingleOrDefault();
            if (stop is null || stop.Created != entry.Time || stop.Quantity != -fills[trade.Market].Where(f => f.SignedQuantity < 0m).Sum(f => f.SignedQuantity)
                || Math.Abs(stop.Trigger - ListingFadeRules.StopPrice(entry.Price, rules.StopFraction)) > tick)
            {
                unprotected++;
                continue;
            }

            Bar? hit = candles.Values.FirstOrDefault(c => c.EventTime.Value > entry.Time && c.High.Value >= stop.Trigger) is { High.Value: > 0m } found ? found : null;
            Fill exit = fills[trade.Market].First(f => f.SignedQuantity > 0m);
            if (trade.Exit == "stop")
            {
                missedStops += hit is not { } bar || bar.EventTime.Value != exit.Time || Math.Abs(exit.Price - Math.Max(stop.Trigger, bar.Open.Value)) > tick ? 1 : 0;
            }
            else
            {
                missedStops += hit is { } bar && bar.EventTime.Value <= exit.Time ? 1 : 0;
                Bar left = candles.GetValueAtIndex(Trade.IndexBefore(candles, exit.Time + 1));

                // The engine's own drawdown limit can act inside an hour, so its closing price is not a candle rule.
                mispriced += trade.Exit != "market" && Math.Abs(exit.Price - HalfRange(left.Close.Value, left.High.Value)) > tick ? 1 : 0;
            }

            overstayed += trade.Exit == "time" && exit.Time - entry.Time != rules.HoldDays * UnixNanos.NanosPerDay ? 1 : 0;
        }

        int names = trades.Max(t => trades.Count(o => o.EntryTime <= t.EntryTime && o.ExitTime > t.EntryTime));
        checks.Add($"entries: {trades.Count} shorts, each {rules.WaitDays} complete days after the first candle", late == 0);
        checks.Add($"size: a fill at the stop costs at most {100m * largest:F3}% of the equity at the end of the entry hour, target {100m * rules.RiskPerName:F1}%", largest < rules.RiskPerName * 1.01m);
        checks.Add("market fills: half the candle's range beyond its close, on both entry and exit", mispriced == 0);
        checks.Add("stops: one reduce-only stop per short, placed in the hour of the entry", unprotected == 0);
        checks.Add("stops: filled in the first candle that touched them, at the trigger or a worse open", missedStops == 0);
        checks.Add($"exits: shorts that were neither stopped nor silent end after exactly {rules.HoldDays} days", overstayed == 0);
        checks.Add($"names: at most {names} open together, limit {rules.MaxNames}", names <= rules.MaxNames);
        decimal gap = HedgeGap(run);
        checks.Add($"hedge: largest difference from the open shorts is {gap} BTC, half a lot is 0.0005", gap <= 0.0005m);
    }

    /// <summary>Compares the netted hedge with what the open shorts ask for, after the last fill of every hour that had one.</summary>
    private static decimal HedgeGap(RunRecord run)
    {
        Dictionary<string, (decimal Short, decimal Hedge)> asked = new(StringComparer.Ordinal);
        decimal held = 0m;
        decimal worst = 0m;
        foreach (IGrouping<long, Fill> hour in run.Fills.GroupBy(f => f.Time))
        {
            decimal price = Trade.LastClose(run.Candles[run.Hedge], hour.Key);
            foreach (Fill fill in hour)
            {
                (decimal sold, decimal hedge) = asked.GetValueOrDefault(fill.Market);
                if (fill.Market == run.Hedge)
                {
                    held += fill.SignedQuantity;
                }
                else if (fill.SignedQuantity < 0m)
                {
                    asked[fill.Market] = (sold - fill.SignedQuantity, hedge - (run.Strategy.HedgeRatio * fill.SignedQuantity * fill.Price / price));
                }
                else
                {
                    // A thin candle can fill an exit in parts; the hedge shrinks in proportion.
                    decimal left = sold - fill.SignedQuantity;
                    asked[fill.Market] = (left, hedge * left / sold);
                }
            }

            worst = Math.Max(worst, Math.Abs(held - asked.Values.Sum(a => a.Hedge)));
        }

        return decimal.Round(worst, 5);
    }

    private static decimal HalfRange(decimal close, decimal extreme) => close + ((extreme - close) / 2m);

    private static decimal Tick(Bar bar) => new(1, 0, 0, false, bar.Close.Precision);

    private static string Usdt(decimal amount) => amount.ToString("N2", CultureInfo.InvariantCulture) + " USDT";

    private sealed class Checks
    {
        public int Failed { get; private set; }

        public void Add(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")}  {what}");
            Failed += passed ? 0 : 1;
        }
    }
}
