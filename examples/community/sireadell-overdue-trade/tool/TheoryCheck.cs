using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Instruments;
using Bytex.Examples;

namespace Sireadell.OverdueTrade.Tool;

/// <summary>What one generated trade used and where it ended, both as a share of its budget.</summary>
public sealed record TheoryTrade(double Movement, double SquaredDistance, bool Target);

/// <summary>
/// Pass mark 4. Runs the strategy's own entry over the Engine's sample generator with the generator's drift divided
/// out, holds each trade until a close is at or beyond its stop or its target, and compares the movement used with the
/// budget. Closes only: the generator draws its wicks apart from its closes, so they are not part of the same walk.
/// </summary>
public static class TheoryCheck
{
    /// <summary>The generator's mean change per candle: (0.5 - 0.48) x 0.002 of the price.</summary>
    public const decimal DriftPerBar = 0.00004m;

    internal static int Run(Dictionary<string, string> options)
    {
        int seeds = (int)Program.Decimal(options, "seeds", 200m);
        int count = (int)Program.Decimal(options, "bars", 20_000m);
        decimal stop = Program.Decimal(options, "stop", 0.008m);
        decimal target = Program.Decimal(options, "target", 0.016m);
        int lastEntry = count - Math.Max(1, (int)Program.Decimal(options, "room", 3_000m));

        List<TheoryTrade> trades = [];
        int unfinished = 0;
        CurrencyPair pair = TestData.BtcUsdt();
        CandleSeries series = new(pair.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        for (int seed = 1; seed <= seeds; seed++)
        {
            List<decimal> closes = Driftless([.. TestData.RandomWalkBars(pair, series, count, 50_000m, seed).Select(b => b.Close.Value)]);
            (IReadOnlyList<TheoryTrade> done, int open) = Trades(closes, stop, target, lastEntry);
            trades.AddRange(done);
            unfinished += open;
        }

        Average movement = Average.Of([.. trades.Select(t => t.Movement)]);
        Average distance = Average.Of([.. trades.Select(t => t.SquaredDistance)]);
        Console.WriteLine(FormattableString.Invariant($"{seeds} seeds x {count} candles, stop {stop}, target {target}: {trades.Count} trades finished, {unfinished} unfinished, {trades.Count(t => t.Target)} reached the target"));
        Console.WriteLine(FormattableString.Invariant($"mean movement used {movement.Mean:0.000} budgets (95 % {movement.Low:0.000} to {movement.High:0.000})"));
        Console.WriteLine(FormattableString.Invariant($"mean squared distance from entry to exit {distance.Mean:0.000} budgets (95 % {distance.Low:0.000} to {distance.High:0.000}); without a trend the two means are equal"));
        bool ok = trades.Count > 0 && Math.Abs(movement.Mean - 1d) <= 0.10;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} mark 4: mean movement within 10 % of the budget");
        return ok ? 0 : 1;
    }

    /// <summary>Close t divided by the growth the generator has built in by then, which leaves a price with no trend.</summary>
    public static List<decimal> Driftless(IReadOnlyList<decimal> closes)
    {
        ArgumentNullException.ThrowIfNull(closes);
        List<decimal> flat = new(closes.Count);
        decimal factor = 1m;
        foreach (decimal close in closes)
        {
            factor /= 1m + DriftPerBar;
            flat.Add(close * factor);
        }

        return flat;
    }

    /// <summary>
    /// The trades of one path, entered at the close of the signal and left at the first close at or beyond a barrier.
    /// Entries stop at <paramref name="lastEntry"/> so that trades still open at the end, which would be the slow
    /// ones, are too few to bend the mean. They are counted all the same.
    /// </summary>
    public static (IReadOnlyList<TheoryTrade> Done, int Open) Trades(IReadOnlyList<decimal> closes, decimal stop, decimal target, int lastEntry)
    {
        ArgumentNullException.ThrowIfNull(closes);
        List<TheoryTrade> done = [];
        List<decimal> seen = new(closes.Count);
        TradeClock? clock = null;
        foreach (decimal close in closes)
        {
            seen.Add(close);
            if (clock is null)
            {
                if (seen.Count <= lastEntry && MovementRule.IsEntry(seen, stop, target))
                {
                    clock = new TradeClock(close);
                }

                continue;
            }

            clock.Add(close);
            decimal entry = clock.EntryPrice;
            bool hitTarget = close >= entry * (1m + target);
            if (hitTarget || close <= entry * (1m - stop))
            {
                decimal budget = MovementRule.Budget(entry, stop, target);
                done.Add(new TheoryTrade((double)(clock.Used / budget), (double)((close - entry) * (close - entry) / budget), hitTarget));
                clock = null;
            }
        }

        return (done, clock is null ? 0 : 1);
    }
}
