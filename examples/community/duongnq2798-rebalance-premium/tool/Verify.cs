using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace RebalancePremium.Tool;

/// <summary>Checks a fresh run against the submitted files and rebuilds its account from the fills alone.</summary>
internal sealed class Verify(string entry, string work)
{
    private const decimal FeeRate = 0.0015m;
    private const decimal StartingBalance = 100_000m;

    /// <summary>The only fields of result.json that depend on when and how fast the run was made.</summary>
    private static readonly string[] TimeVarying = ["runStarted", "runFinished", "elapsedSeconds"];

    private readonly MarketArchive _catalog = new($"{work}/catalog");
    private readonly Dictionary<string, IReadOnlyList<Bar>> _bars = new(StringComparer.Ordinal);
    private int _failures;

    public async Task<int> RunAsync(CancellationToken ct)
    {
        string fresh = $"{work}/reports/rebalance-premium/result.json";
        if (!File.Exists(fresh))
        {
            Console.Error.WriteLine($"{fresh} is missing. Run the backtest first.");
            return 1;
        }

        foreach (CandleSeries series in _catalog.CandleSeriesDefinitions())
        {
            _bars.Add(series.MarketKey.Symbol.Value, await _catalog.BarsAsync(series, ct: ct).ConfigureAwait(false));
        }

        if (_bars.Count == 0)
        {
            Console.Error.WriteLine($"No candles in {work}/catalog. Run the prepare command first.");
            return 1;
        }

        foreach (string[] frozen in File.ReadLines($"{entry}/freeze.txt").Where(l => !l.StartsWith('#')).Select(l => l.Split("  ")))
        {
            Check($"{frozen[1]} is as frozen before the holdout", frozen[0] == HashOfText($"{entry}/{frozen[1]}"));
        }

        Check("result.json equals the submitted one, ignoring " + string.Join(", ", TimeVarying), Canonical(fresh) == Canonical($"{entry}/result.json"));
        RunReport headline = RunReport.Load(fresh);
        Replay(headline);
        ProfitSources(headline);

        Dictionary<string, RunReport> runs = new(StringComparer.Ordinal) { [headline.RunId] = headline };
        foreach (string id in Study.RunIds($"{work}/study"))
        {
            string path = $"{work}/reports/{id}/result.json";
            if (File.Exists(path))
            {
                runs.Add(id, RunReport.Load(path));
            }
        }

        CompareTable("study.csv", "run,window," + Figures.Header, FigureRows(runs).Concat(BenchmarkRows(headline)));
        bool complete = false;
        if (runs.TryGetValue("ablation-drift", out RunReport? drift) && runs.TryGetValue("ablation-rebalance", out RunReport? rebalance)
            && runs.TryGetValue("ablation-drawdownBrake", out RunReport? top))
        {
            complete = true;
            CompareTable("premium.csv", "window,half_gap,over_average_coin,holding_over_average_coin,over_holding,measured,fees_difference,paired_t", PremiumRows(drift, rebalance));
            Check("the engine limits never act: the top rung without them trades the same", top.Fills.SequenceEqual(headline.Fills));
            HoldoutCriteria(drift, rebalance, top);
        }
        else
        {
            Console.WriteLine("SKIPPED premium.csv and the holdout criteria: they need the ablation runs");
        }

        if (runs.TryGetValue("check-cash", out RunReport? cash))
        {
            Check("a cash account trades the same as the margin account at leverage 1", cash.Fills.SequenceEqual(headline.Fills));
        }

        Console.WriteLine(_failures > 0 ? $"FAIL: {_failures} check(s)" : complete ? "PASS" : "PASS (submitted run only)");
        return _failures == 0 ? 0 : 1;
    }

    private void Check(string what, bool passed)
    {
        Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {what}");
        _failures += passed ? 0 : 1;
    }

    /// <summary>SHA-256 with Unix line ends, whatever git made of them on checkout.</summary>
    private static string HashOfText(string path) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(File.ReadAllText(path).ReplaceLineEndings("\n"))));

    private static string Canonical(string path)
    {
        JsonObject result = JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
        foreach (string field in TimeVarying)
        {
            result.Remove(field);
        }

        return result.ToJsonString();
    }

    // ----- The account rebuilt from the fills -----

    private void Replay(RunReport run)
    {
        Dictionary<(string, UnixNanos), Bar> byClose = _bars.SelectMany(b => b.Value.Select(bar => (b.Key, bar))).ToDictionary(b => (b.Key, b.bar.EventTime), b => b.bar);
        Dictionary<string, decimal> held = new(StringComparer.Ordinal);
        Dictionary<string, decimal> last = new(StringComparer.Ordinal);
        Queue<Fill> fills = new(run.Fills);
        decimal cash = StartingBalance;
        decimal lowestCash = cash;
        decimal widest = 0m;
        decimal invested = 0m;
        foreach ((UnixNanos time, decimal equity) in run.Equity)
        {
            while (fills.TryPeek(out Fill? fill) && fill.Time <= time)
            {
                fills.Dequeue();
                held[fill.Symbol] = held.GetValueOrDefault(fill.Symbol) + (fill.IsBuy ? fill.Quantity : -fill.Quantity);
                cash += (fill.IsBuy ? -fill.Notional : fill.Notional) - fill.Commission;
                lowestCash = Math.Min(lowestCash, cash);
            }

            foreach (string symbol in _bars.Keys)
            {
                if (byClose.TryGetValue((symbol, time), out Bar bar))
                {
                    last[symbol] = bar.Close.Value;
                }
            }

            decimal coins = held.Sum(h => h.Value * last[h.Key]);
            widest = Math.Max(widest, Math.Abs(cash + coins - equity));
            invested += coins / equity / run.Equity.Count;
        }

        Check($"equity rebuilt from {run.Fills.Count} fills and the candles: {run.Equity.Count} points, widest gap {widest.ToString("F6", CultureInfo.InvariantCulture)} USDT", fills.Count == 0 && widest < 0.01m);
        Check($"no credit: cash never falls below {lowestCash.ToString("F2", CultureInfo.InvariantCulture)} USDT, no coin is sold short", lowestCash >= 0m && held.Values.All(q => q >= 0m));
        Check("every fill is at the open of the candle it is stamped with", run.Fills.All(f => byClose.TryGetValue((f.Symbol, f.Time), out Bar bar) && bar.Open.Value == f.Price));
        Console.WriteLine($"Invested on average: {invested.ToString("P0", CultureInfo.InvariantCulture)} of equity");
        Check("every fee is 0.15% of the traded value", run.Fills.All(f => Math.Abs(f.Commission - f.Notional * FeeRate) < 0.000001m));
    }

    private void ProfitSources(RunReport run)
    {
        Dictionary<string, decimal> profit = new(StringComparer.Ordinal);
        foreach (IGrouping<string, Fill> coin in run.Fills.GroupBy(f => f.Symbol, StringComparer.Ordinal))
        {
            decimal left = coin.Sum(f => f.IsBuy ? f.Quantity : -f.Quantity);
            profit[coin.Key] = coin.Sum(f => (f.IsBuy ? -f.Notional : f.Notional) - f.Commission) + left * _bars[coin.Key].Last(b => b.EventTime <= run.Equity[^1].Time).Close.Value;
        }

        decimal total = profit.Values.Sum();
        Console.WriteLine($"Profit {total.ToString("F2", CultureInfo.InvariantCulture)} USDT, by coin: " +
            string.Join(", ", profit.OrderByDescending(p => p.Value).Select(p => $"{p.Key[..^4]} {(p.Value / total).ToString("P0", CultureInfo.InvariantCulture)}")));
        foreach (Window window in Window.All().Take(2).Where(w => Covers(run, w)))
        {
            double[] days = [.. Figures.DailyLogGrowth(run, window).OrderDescending()];
            Console.WriteLine($"{window.Name}: log growth {Figures.Rounded(days.Sum())}, without the best 10 of {days.Length} days {Figures.Rounded(days.Skip(10).Sum())}");
        }
    }

    // ----- The tables of the README -----

    private static bool Covers(RunReport run, Window window) => run.Equity[^1].Time >= Figures.Midnight(window.To);

    /// <summary>Year by year for the ablation, the two long windows for everything else.</summary>
    private static IEnumerable<string> FigureRows(Dictionary<string, RunReport> runs) => runs.SelectMany(r => Window.All()
        .Take(r.Key.StartsWith("ablation-", StringComparison.Ordinal) ? int.MaxValue : 2)
        .Where(w => Covers(r.Value, w))
        .Select(w => $"{r.Key},{w.Name},{Figures.Of(r.Value, w).ToCsv()}"));

    /// <summary>
    /// BTC alone, and the mix of BTC and cash that was as volatile as the submitted run. The share is only known
    /// afterwards and no fee is charged, so this is a yardstick and not a strategy.
    /// </summary>
    private IEnumerable<string> BenchmarkRows(RunReport run)
    {
        RunReport btc = RunReport.Holding(_bars["BTCUSDT"], 1m);
        foreach (Window window in Window.All().Take(2))
        {
            Figures alone = Figures.Of(btc, window);
            decimal share = decimal.Round((decimal)(Figures.Of(run, window).Volatility / alone.Volatility), 2);
            yield return $"btc,{window.Name},{alone.ToCsv()}";
            yield return $"btc-{share.ToString(CultureInfo.InvariantCulture)}-and-cash,{window.Name},{Figures.Of(RunReport.Holding(_bars["BTCUSDT"], share), window).ToCsv()}";
        }
    }

    /// <summary>The criteria of freeze.txt. They judge the idea, not the reproduction, so they do not change the exit code.</summary>
    private void HoldoutCriteria(RunReport drift, RunReport rebalance, RunReport top)
    {
        Window holdout = Window.All().ElementAt(1);
        List<(double Measured, Textbook Theory)> years = [.. Window.Years().Where(y => y.From >= holdout.From)
            .Select(y => (Figures.Of(rebalance, y).LogGrowth - Figures.Of(drift, y).LogGrowth, Theory(y)))];
        Figures full = Figures.Of(top, holdout);
        Figures held = Figures.Of(drift, holdout);
        Criterion("1 rebalancing earns less than the textbook gap every year and loses to holding overall", years.All(y => y.Measured < y.Theory.HalfGap) && years.Sum(y => y.Measured) < 0d);
        Criterion("2 the exact identity is within 0.06 of the measured effect every year", years.All(y => Math.Abs(y.Measured - y.Theory.OverHolding) <= 0.06));
        Criterion("3 volatility 15% to 30%, drawdown at most 50% and at most 0.6 of drift's", full.Volatility is >= 0.15 and <= 0.30 && full.MaxDrawdown <= Math.Min(0.5, 0.6 * held.MaxDrawdown));
        Criterion("4 Sharpe ratio not below drift's", full.Sharpe >= held.Sharpe);

        static void Criterion(string what, bool met) => Console.WriteLine($"{(met ? "MET" : "NOT MET")} holdout criterion {what}");
    }

    private Textbook Theory(Window year) =>
        Textbook.Of([.. Study.Universe($"{entry}/backtest.json").Last(u => u.From <= year.From).Members.Select(m => Midnights(m, year))]);

    private IEnumerable<string> PremiumRows(RunReport drift, RunReport rebalance)
    {
        List<(Window Window, Textbook Theory)> years = [.. Window.Years().Where(w => Covers(drift, w)).Select(w => (w, Theory(w)))];

        foreach (Window window in Window.All().Where(w => Covers(drift, w)))
        {
            Textbook[] parts = [.. years.Where(y => y.Window.From >= window.From && y.Window.To <= window.To).Select(y => y.Theory)];
            Figures held = Figures.Of(drift, window);
            Figures traded = Figures.Of(rebalance, window);
            yield return window.Name + "," + string.Join(',', new[]
            {
                parts.Sum(p => p.HalfGap), parts.Sum(p => p.OverAverageCoin), parts.Sum(p => p.HoldingOverAverageCoin), parts.Sum(p => p.OverHolding),
                traded.LogGrowth - held.LogGrowth, FeeDrag(rebalance, window) - FeeDrag(drift, window), Figures.PairedT(rebalance, drift, window),
            }.Select(Figures.Rounded));
        }
    }

    /// <summary>Each fee as a fraction of the equity it was paid from, summed: the log growth lost to fees.</summary>
    private static double FeeDrag(RunReport run, Window window)
    {
        Dictionary<UnixNanos, decimal> equity = run.Equity.ToDictionary(p => p.Time, p => p.Equity);
        return run.Fills.Where(f => f.Time > Figures.Midnight(window.From) && f.Time <= Figures.Midnight(window.To)).Sum(f => (double)(f.Commission / equity[f.Time]));
    }

    /// <summary>Closes at every midnight of the window. A coin that stopped trading keeps its last price.</summary>
    private decimal[] Midnights(string symbol, Window window)
    {
        Dictionary<UnixNanos, decimal> closes = _bars[symbol].ToDictionary(b => b.EventTime, b => b.Close.Value);
        List<decimal> midnights = [];
        for (DateOnly day = window.From; day <= window.To; day = day.AddDays(1))
        {
            midnights.Add(closes.TryGetValue(Figures.Midnight(day), out decimal close) ? close : midnights[^1]);
        }

        return [.. midnights];
    }

    /// <summary>Writes the fresh table beside the reports and compares every row of it with the submitted file.</summary>
    private void CompareTable(string name, string header, IEnumerable<string> rows)
    {
        List<string> fresh = [.. rows];
        File.WriteAllText($"{work}/{name}", new StringBuilder().AppendJoin('\n', fresh.Prepend(header)).Append('\n').ToString());
        string submitted = $"{entry}/{name}";
        HashSet<string> expected = File.Exists(submitted) ? [.. File.ReadLines(submitted)] : [];
        List<string> different = [.. fresh.Where(r => !expected.Contains(r))];
        foreach (string row in different)
        {
            Console.WriteLine($"  not in the submitted {name}: {row}");
        }

        Check($"{fresh.Count} of {Math.Max(0, expected.Count - 1)} rows of {name} recomputed and equal", different.Count == 0);
    }
}
