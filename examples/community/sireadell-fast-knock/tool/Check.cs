using Bytex.Core.Model.Data;

namespace Sireadell.FastKnock.Tool;

/// <summary>
/// Pass mark 1. From the candles, the ladder prices and nothing else it works out when each step is first traded
/// through, which steps were too fast and which orders had to be cancelled, and compares that with the saved run. It
/// also replays the account from its fills.
/// </summary>
internal static class Check
{
    public static int Run(Dictionary<string, string> options)
    {
        Replay run = Replay.Load(Program.Need(options, "result"));
        string catalog = Program.Need(options, "catalog");
        string mode = options.GetValueOrDefault("mode", "fastKnock");
        Dictionary<string, List<Bar>> candles = run.Orders.Select(o => o.Market).Distinct().ToDictionary(m => m, m => Replay.Candles(catalog, m), StringComparer.Ordinal);

        bool account = Account(run, candles);
        bool ladders = Ladders(run, candles, mode);
        int steps = run.Lots.Count();
        int fast = run.Lots.Count(l => l.Fast);
        int firstFast = run.Ladders.Count(l => l.Lots[0] is { At: not 0, Fast: true });
        Program.Print($"ladders laid {run.Ladders.Count}, with a first fill {run.Ladders.Count(l => l.Lots.Any(x => x.At != 0))}, steps filled {steps}");
        Program.Print($"first step too fast in {firstFast} of {run.Ladders.Count} ladders ({100m * firstFast / run.Ladders.Count:0.0} %); a steady trendless price gives a little under 5 %");
        Program.Print($"steps too fast {fast} of {steps}: pull chance for the random control {(decimal)fast / Math.Max(1, steps):0.000}");
        Program.Print($"return {100m * run.Return:0.00} %, max drawdown {100m * run.Drawdown:0.00} %, return / drawdown {run.Ratio:0.000}, fees {run.Fills.Sum(f => f.Fee):0.00} USDT");
        return account && ladders ? 0 : 1;
    }

    private static bool Account(Replay run, Dictionary<string, List<Bar>> candles)
    {
        decimal cash = run.StartCash;
        decimal lowest = cash;
        Dictionary<string, decimal> coins = candles.Keys.ToDictionary(m => m, _ => 0m, StringComparer.Ordinal);
        Dictionary<string, int> at = candles.Keys.ToDictionary(m => m, _ => -1, StringComparer.Ordinal);
        int next = 0;
        int inside = 0;
        decimal gap = 0m;
        decimal exposure = 0m;
        foreach ((long now, decimal engine) in run.Curve)
        {
            foreach ((string market, List<Bar> bars) in candles)
            {
                while (at[market] + 1 < bars.Count && bars[at[market] + 1].EventTime.Value <= now)
                {
                    at[market]++;
                }
            }

            while (next < run.Fills.Count && run.Fills[next].At <= now)
            {
                SavedFill fill = run.Fills[next++];
                decimal signed = fill.Buy ? fill.Quantity : -fill.Quantity;
                coins[fill.Market] += signed;
                cash -= (signed * fill.Price) + fill.Fee;
                lowest = Math.Min(lowest, cash);
                Bar bar = candles[fill.Market][at[fill.Market]];
                inside += bar.EventTime.Value == fill.At && fill.Price >= bar.Low.Value && fill.Price <= bar.High.Value ? 1 : 0;
            }

            decimal held = coins.Sum(c => at[c.Key] < 0 ? 0m : c.Value * candles[c.Key][at[c.Key]].Close.Value);
            gap = Math.Max(gap, Math.Abs(cash + held - engine));
            exposure += held / engine;
        }

        bool curveOk = gap <= 0.01m && next == run.Fills.Count;
        bool insideOk = inside == run.Fills.Count;
        bool cashOk = lowest >= 0m && coins.Values.All(c => c >= 0m);
        Program.Print($"{Word(curveOk)} equity curve: {run.Curve.Count} points compared, largest gap {gap:0.########} USDT");
        Program.Print($"{Word(insideOk)} fills inside their candle: {inside} of {run.Fills.Count}");
        Program.Print($"{Word(cashOk)} no borrowing: lowest cash {lowest:0.00} USDT; average exposure {100m * exposure / run.Curve.Count:0.0} %");
        return curveOk && insideOk && cashOk;
    }

    private static bool Ladders(Replay run, Dictionary<string, List<Bar>> candles, string mode)
    {
        int wrongFills = 0;
        int wrongPulls = 0;
        int pulls = 0;
        int pulledOrders = 0;
        foreach (SavedLadder ladder in run.Ladders)
        {
            List<Bar> bars = candles[ladder.Market];
            long expiry = ladder.Start + (96 * 60 * Replay.Minute);
            int from = First(bars, ladder.Start);
            decimal start = bars[from].Close.Value;

            long[] through = new long[4];
            long? pull = null;
            for (int i = from + 1; i < bars.Count && bars[i].EventTime.Value < expiry && pull is null; i++)
            {
                long now = bars[i].EventTime.Value;
                bool any = false;
                for (int k = 0; k < 4; k++)
                {
                    if (through[k] == 0 && bars[i].Low.Value < ladder.Lots[k].Order.Price)
                    {
                        through[k] = now;
                        any = true;
                    }
                }

                if (any && Pulls(ladder.Start, through, now, mode) && through.Contains(0))
                {
                    pull = now;
                }
            }

            pulls += pull is null ? 0 : 1;
            for (int k = 0; k < 4; k++)
            {
                Lot lot = ladder.Lots[k];
                wrongFills += lot.At == through[k] ? 0 : 1;
                bool cancelled = lot.Order.Status == "canceled" && lot.At == 0;
                bool expected = through[k] == 0 && pull is not null;
                pulledOrders += expected ? 1 : 0;
                bool late = lot.Order.Last >= run.End;
                wrongPulls += cancelled == expected && (!cancelled || lot.Order.Last == pull) ? 0 : late && !expected ? 0 : 1;
            }

            if (start <= ladder.Lots[0].Order.Price)
            {
                wrongFills++;
            }
        }

        Program.Print($"{Word(wrongFills == 0)} step times: {run.Ladders.Count * 4} worked out from the candles, {wrongFills} differ from the run");
        Program.Print($"{Word(wrongPulls == 0)} pulls ({mode}): {pulls} ladders pulled, {pulledOrders} orders cancelled, {wrongPulls} orders differ from the run");
        return wrongFills == 0 && wrongPulls == 0;
    }

    /// <summary>Whether a step first traded through at <paramref name="now"/> sets the rule off.</summary>
    private static bool Pulls(long start, long[] through, long now, string mode)
    {
        long before = start;
        bool pull = false;
        for (int k = 0; k < 4; k++)
        {
            if (through[k] == 0)
            {
                continue;
            }

            if (through[k] == now)
            {
                // Every step is half a weekly move under the one before: 7 days x 0.25 / 3.8415.
                bool fast = (now - before) * 3.8415m <= 2_520m * Replay.Minute;
                pull |= mode switch { "fastKnock" => fast, "pullSlow" => !fast, _ => false };
            }

            before = through[k];
        }

        return pull;
    }

    private static int First(List<Bar> bars, long at)
    {
        int low = 0;
        int high = bars.Count - 1;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (bars[middle].EventTime.Value < at)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private static string Word(bool passed) => passed ? "PASS" : "FAIL";
}
