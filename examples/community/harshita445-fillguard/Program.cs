using System;
using System.Linq;
using System.Collections.Generic;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Examples;
using Bytex.Data;

namespace Community.FillGuard;

internal static class Program
{
    private static void Require(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
    }

    public static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "self-test")
        {
            var sample = new EntrySample(100m, 2m, false);
            Require(sample.Add(new TradeId("1"), 0.5m, 102m, 100m), "accept first partial");
            Require(!sample.Add(new TradeId("1"), 0.5m, 102m, 100m), "duplicate is ignored");
            Require(sample.Add(new TradeId("2"), 1.5m, 101m, null), "accept later partial without native reference");
            Require(sample.Complete && sample.Bps == 125m && sample.NativeQuantity == 0.5m, "weighted full-order cost and native coverage");
            var guard = new GuardState(8m, 2, 120);
            guard.Observe(10, 9, false);
            guard.Observe(20, 7, false);
            Require(!guard.NeedsProbe && guard.ConsecutiveBad == 0, "healthy order resets streak");
            guard.Observe(30, 9, false);
            guard.Observe(40, 12, false);
            Require(guard.IsPaused(159) && !guard.IsPaused(160) && guard.NeedsProbe, "cooldown until boundary");
            guard.Observe(160, null, true);
            Require(guard.IsPaused(279) && !guard.IsPaused(280), "unfilled probe cannot reopen gate");
            guard.Observe(280, 9, true);
            Require(guard.IsPaused(399), "bad probe reopens cooldown");
            guard.Observe(400, 8, true);
            Require(!guard.NeedsProbe && guard.ConsecutiveBad == 0, "healthy probe resumes normal sizing");
            return 0;
        }
        if (args.Length != 4 || args[0] != "catalog") throw new ArgumentException("catalog <path> <seed> <normal|stress>");
        var instrument = TestData.BtcUsdt();
        CandleSeries series = new(instrument.Id, new SamplingRule(1, SamplingMethod.Minute, PriceType.Last));
        int seed = int.Parse(args[2]);
        bool stress = args[3] == "stress";
        if (!stress && args[3] != "normal") throw new ArgumentException("Unknown scenario");
        var original = TestData.RandomWalkBars(instrument, series, 5000, seed: seed);
        var bars = new List<Bar>();
        for (int i = 0; i < original.Count; i++)
        {
            var x = original[i];
            // Preserve each open and close. Stress changes only the wick width in
            // fixed, ex-ante intervals; prices are synthetic, not market history.
            decimal multiplier = stress && (i / 500) % 2 == 1 ? 12m : 1m;
            decimal top = Math.Max(x.Open.Value, x.Close.Value);
            decimal bottom = Math.Min(x.Open.Value, x.Close.Value);
            decimal high = top + (x.High.Value - top) * multiplier;
            decimal low = Math.Max(1m, bottom - (bottom - x.Low.Value) * multiplier);
            bars.Add(new Bar(series, x.Open, instrument.MakePrice(high), instrument.MakePrice(low),
                x.Close, x.Volume, x.EventTime, x.CreatedTime));
        }
        MarketArchive catalog = new(args[1]);
        catalog.WriteInstrumentsAsync([instrument]).GetAwaiter().GetResult();
        catalog.WriteBarsAsync(bars).GetAwaiter().GetResult();
        Console.WriteLine($"Generated {bars.Count} {args[3]} candles, seed={seed}");
        return 0;
    }
}
