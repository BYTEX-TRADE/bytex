using System.Diagnostics;
using System.Globalization;
using System.Text;
using Bytex.Data;

namespace TaxJar.Lab;

/// <summary>Moves Tax Jar's pauses to random dates, to see whether the tax picks better times to stop than chance.</summary>
internal static class ControlTest
{
    private const int RandomRuns = 200;
    private const int Seed = 20231231;
    private static readonly string[] _coins = ["BTC", "ETH", "BNB", "XRP", "LTC", "ADA", "LINK", "TRX"];
    private static readonly DateTimeOffset _from = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _to = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _step = TimeSpan.FromHours(4);

    public static async Task RunAsync(string catalog, string output)
    {
        Stopwatch clock = Stopwatch.StartNew();
        MarketArchive archive = new(catalog);
        StringBuilder runs = new("coin,trend,version,run,worst_fall_after_tax,times_after_tax,share_of_time_held\n");
        Console.WriteLine("test | worst fall: jar, middle random, jar smaller than x% | money: jar, middle random, jar beats x% | time held: jar, random | strict: worst fall, money, time held, jar money beats x%");
        int passes = 0, strictPasses = 0, richer = 0, strictRicher = 0;
        for (int test = 0; test < _coins.Length * 2; test++)
        {
            string coin = _coins[test / 2];
            bool daily = test % 2 == 1;
            Market[] market = [await Market.LoadAsync(archive, coin).ConfigureAwait(false)];
            TaxJarConfig config = new()
            {
                CandleSeries = [market[0].Series],
                EmaPeriod = daily ? 50 : 200,
                DailyTrend = daily,
                MaxCoinShare = 1m,
                TradeFrom = _from,
                SellEverythingAt = _to,
            };

            Outcome jar = Lab.Run(market, config);
            List<PauseWindow> real = [.. jar.JarPauses.Where(p => p.To > p.From)];
            Outcome replay = Lab.Run(market, config with { FixedPauses = real });
            if (replay.EndAfterTax != jar.EndAfterTax || replay.WorstFallAfter != jar.WorstFallAfter)
            {
                throw new InvalidOperationException($"{coin}: replaying the real pauses as fixed ones changed the result.");
            }

            Random random = new(Seed + test);
            List<PauseWindow>[] draws = [.. Enumerable.Range(0, RandomRuns).Select(_ => Scatter(real, _from, _to, random))];
            Outcome[] plain = new Outcome[RandomRuns], strict = new Outcome[RandomRuns];
            Parallel.For(0, RandomRuns, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount * 3 / 4) }, i =>
            {
                plain[i] = Lab.Run(market, config with { FixedPauses = draws[i] });
                strict[i] = Lab.Run(market, config with { FixedPauses = draws[i], SellWhenPaused = true });
            });

            string trend = daily ? "daily-50" : "4h-200";
            Write(runs, coin, trend, "jar", 0, jar);
            for (int i = 0; i < RandomRuns; i++)
            {
                Write(runs, coin, trend, "random", i, plain[i]);
                Write(runs, coin, trend, "random-strict", i, strict[i]);
            }

            bool pass = jar.WorstFallAfter < Middle(plain, o => o.WorstFallAfter);
            passes += pass ? 1 : 0;
            strictPasses += jar.WorstFallAfter < Middle(strict, o => o.WorstFallAfter) ? 1 : 0;
            richer += jar.EndAfterTax > Middle(plain, o => o.EndAfterTax) ? 1 : 0;
            strictRicher += jar.EndAfterTax > Middle(strict, o => o.EndAfterTax) ? 1 : 0;
            Console.WriteLine($"{coin} {trend} {(pass ? "yes" : "NO")} | {jar.WorstFallAfter:P1} {Middle(plain, o => o.WorstFallAfter):P1} {Share(plain, o => jar.WorstFallAfter < o.WorstFallAfter):P0} | {jar.TimesAfter:F2} {Middle(plain, o => o.TimesAfter):F2} {Share(plain, o => jar.EndAfterTax > o.EndAfterTax):P0} | {Held(jar):P0} {Middle(plain, Held):P0} | {Middle(strict, o => o.WorstFallAfter):P1} {Middle(strict, o => o.TimesAfter):F2} {Middle(strict, Held):P0} {Share(strict, o => jar.EndAfterTax > o.EndAfterTax):P0}");
        }

        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "control-test.csv"), runs.ToString()).ConfigureAwait(false);
        Console.WriteLine($"Smaller worst fall than the middle random run: {passes} of 16. {(passes >= 12 ? "PASS" : "FAIL")} (needs 12).");
        Console.WriteLine($"More money than the middle random run: {richer} of 16.");
        Console.WriteLine($"Strict version, not part of the pass mark: smaller worst fall {strictPasses} of 16, more money {strictRicher} of 16.");
        Console.Error.WriteLine($"{clock.Elapsed.TotalSeconds:F0} seconds");
    }

    /// <summary>The same pauses in a random order, with the free time between them split at random.</summary>
    public static List<PauseWindow> Scatter(List<PauseWindow> pauses, DateTimeOffset from, DateTimeOffset to, Random random)
    {
        int[] lengths = [.. pauses.Select(p => (int)((p.To - p.From) / _step))];
        random.Shuffle(lengths);
        int free = (int)((to - from) / _step) - lengths.Sum();
        int[] offsets = [.. lengths.Select(_ => random.Next(free + 1)).Order()];
        List<PauseWindow> placed = [];
        int used = 0;
        for (int i = 0; i < lengths.Length; i++)
        {
            DateTimeOffset start = from + ((offsets[i] + used) * _step);
            placed.Add(new PauseWindow(start, start + (lengths[i] * _step)));
            used += lengths[i];
        }

        return placed;
    }

    private static decimal Held(Outcome o) => (decimal)(o.TimeHeld / (_to - _from));

    private static decimal Share(Outcome[] runs, Func<Outcome, bool> which) => (decimal)runs.Count(which) / runs.Length;

    public static decimal Middle(Outcome[] runs, Func<Outcome, decimal> figure)
    {
        decimal[] sorted = [.. runs.Select(figure).Order()];
        return (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2m;
    }

    private static void Write(StringBuilder csv, string coin, string trend, string version, int run, Outcome o) =>
        csv.Append(CultureInfo.InvariantCulture, $"{coin},{trend},{version},{run},{o.WorstFallAfter:F4},{o.TimesAfter:F4},{Held(o):F4}\n");
}
