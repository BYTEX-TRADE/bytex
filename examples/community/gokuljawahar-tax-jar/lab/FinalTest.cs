using System.Globalization;
using System.Text;
using Bytex.Data;

namespace TaxJar.Lab;

/// <summary>The locked comparison: BTC and ETH, a quarter of the account in each, against the four rivals in RULES.md.</summary>
internal static class FinalTest
{
    private const int RandomRuns = 200;
    private const int Seed = 20231231;

    public static async Task RunAsync(string catalog, DateTimeOffset from, DateTimeOffset to, string output)
    {
        MarketArchive archive = new(catalog);
        Market btc = await Market.LoadAsync(archive, "BTC").ConfigureAwait(false);
        Market eth = await Market.LoadAsync(archive, "ETH").ConfigureAwait(false);
        StringBuilder csv = new("account,version,start_usdt,end_before_tax_usdt,tax_usdt,end_after_tax_usdt,worst_fall_before_tax,worst_fall_after_tax,trades,winners,share_of_time_held\n");
        StringBuilder years = new("account,version,tax_year_start,profit_before_tax_usdt,tax_usdt\n");
        List<(string Name, Outcome Jar, Outcome Trend, decimal? RandomFall)> accounts = [];
        int test = 0;
        foreach ((string name, Market[] markets) in new[] { ("BTC and ETH", new[] { btc, eth }), ("BTC alone", [btc]), ("ETH alone", [eth]) })
        {
            TaxJarConfig config = new() { CandleSeries = [.. markets.Select(m => m.Series)], TradeFrom = from, SellEverythingAt = to };
            Outcome jar = Lab.Run(markets, config);
            Outcome trend = Lab.Run(markets, config with { UseJar = false });
            Outcome untaxed = Lab.Run(markets, config with { UseJar = false, Tax = new TaxRules { Rate = 0m } });
            Outcome hold = Lab.Run(markets, config with { UseJar = false, HoldOnly = true });
            foreach ((string version, Outcome o) in new[] { ("tax jar", jar), ("trend", trend), ("trend, no tax at all", untaxed), ("hold", hold) })
            {
                Write(name, version, o);
                foreach (TaxYear y in o.Years)
                {
                    years.Append(CultureInfo.InvariantCulture, $"{name},\"{version}\",{y.StartYear},{y.Profit:F2},{y.Tax:F2}\n");
                }
            }

            List<PauseWindow> pauses = [.. jar.JarPauses.Where(p => p.To > p.From)];
            Console.WriteLine($"  {name} pauses: {(pauses.Count == 0 ? "none" : string.Join("; ", pauses.Select(p => $"{p.From:yyyy-MM-dd HH:mm} to {p.To:yyyy-MM-dd HH:mm}")))}");
            decimal? middleFall = null;
            if (markets.Length == 1)
            {
                Random random = new(Seed + test++);
                List<PauseWindow>[] draws = [.. Enumerable.Range(0, RandomRuns).Select(_ => ControlTest.Scatter(pauses, from, to, random))];
                Outcome[] runs = new Outcome[RandomRuns];
                Parallel.For(0, RandomRuns, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) },
                    i => runs[i] = Lab.Run(markets, config with { FixedPauses = draws[i] }));
                middleFall = ControlTest.Middle(runs, o => o.WorstFallAfter);
                Console.WriteLine($"  {name} middle of {RandomRuns} random runs: worst fall {middleFall:P2}, before tax {ControlTest.Middle(runs, o => o.EndBeforeTax):F2}, after tax {ControlTest.Middle(runs, o => o.EndAfterTax):F2}; tax jar ended above {runs.Count(o => jar.EndAfterTax > o.EndAfterTax)} of them");
            }

            accounts.Add((name, jar, trend, middleFall));
        }

        Outcome main = accounts[0].Jar;
        var alone = accounts.Skip(1).ToList();
        Mark("1. Smaller worst fall than the plain trend rule, on both coins", alone.All(a => a.Jar.WorstFallAfter < a.Trend.WorstFallAfter));
        Mark("2. Smaller worst fall than the middle random-pause run, on both coins", alone.All(a => a.Jar.WorstFallAfter < a.RandomFall));
        Mark("3. Worst fall under 25%", main.WorstFallAfter < 0.25m);
        Mark("4. More money after tax than it started with", main.EndAfterTax > main.Start);
        Console.WriteLine("5. Same result when run twice: compare two runs' files");

        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "comparison.csv"), csv.ToString()).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(output, "tax-years.csv"), years.ToString()).ConfigureAwait(false);

        void Write(string account, string version, Outcome o)
        {
            csv.Append(CultureInfo.InvariantCulture, $"{account},\"{version}\",{o.Start:F2},{o.EndBeforeTax:F2},{o.Tax:F2},{o.EndAfterTax:F2},{o.WorstFallBefore:F4},{o.WorstFallAfter:F4},{o.Trades},{o.Winners},{(decimal)(o.TimeHeld / (to - from)):F4}\n");
            Console.WriteLine($"{account} | {version} | before tax {o.EndBeforeTax:F2} | after tax {o.EndAfterTax:F2} | worst fall after tax {o.WorstFallAfter:P2} | {o.Trades} trades, {o.Winners} winners");
        }

        static void Mark(string text, bool passed) => Console.WriteLine($"{text}: {(passed ? "PASS" : "FAIL")}");
    }
}
