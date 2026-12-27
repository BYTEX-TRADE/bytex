using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using TaxJar;
using TaxJar.Lab;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
switch (args)
{
    case ["fetch", string coins, string first, string last, string folder]:
        await Fetch.RunAsync(coins.Split(','), first, last, folder).ConfigureAwait(false);
        return 0;
    case ["quick", string catalog, string output]:
        await QuickTest.RunAsync(catalog, output).ConfigureAwait(false);
        return 0;
    case ["control", string catalog, string output]:
        await ControlTest.RunAsync(catalog, output).ConfigureAwait(false);
        return 0;
    case ["final", string catalog, string from, string to, string output]:
        await FinalTest.RunAsync(catalog, Day(from), Day(to), output).ConfigureAwait(false);
        return 0;
    default:
        Console.Error.WriteLine("""
            fetch <BTC,ETH> <first month> <last month> <folder>   download candles and check them against Binance's checksums
            quick <catalog> <folder>                              trend against holding, 8 coins, 2020 to 2023
            control <catalog> <folder>                            the jar's pauses against random ones, 2020 to 2023
            final <catalog> <first day> <end day> <folder>        the locked BTC and ETH comparison
            """);
        return 1;
}

static DateTimeOffset Day(string text) => DateTimeOffset.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

/// <summary>The brief's first question: does trend trading beat holding before tax, and after it?</summary>
internal static class QuickTest
{
    private static readonly string[] _coins = ["BTC", "ETH", "BNB", "XRP", "LTC", "ADA", "LINK", "TRX"];
    private static readonly DateTimeOffset _from = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset _to = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private sealed record Setting(string Name, decimal OneTickSlip, bool IgnoreFeesInGain);

    private static readonly Setting[] _settings =
    [
        new("A engine fills, fees reduce gain", 0m, false),
        new("B one-tick fills, fees reduce gain", 1m, false),
        new("C engine fills, fees ignored in gain", 0m, true),
        new("D one-tick fills, fees ignored in gain", 1m, true),
    ];

    private static readonly string[] _kinds = ["hold", "trend-untaxed", "trend-taxed", "jar", "jar-literal"];

    public static async Task RunAsync(string catalog, string output)
    {
        List<(Setting Setting, string Coin, bool Daily, string Kind)> jobs =
        [
            .. from s in _settings
               from c in _coins
               from d in new[] { false, true }
               from k in _kinds
               select (s, c, d, k),
        ];
        ConcurrentDictionary<(string, string, bool, string), Outcome> done = new();
        await Parallel.ForEachAsync(jobs, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, async (job, _) =>
        {
            TaxJarConfig config = new()
            {
                CandleSeries = [Lab.Series(job.Coin)],
                EmaPeriod = job.Daily ? 50 : 200,
                DailyTrend = job.Daily,
                HoldOnly = job.Kind == "hold",
                UseJar = job.Kind.StartsWith("jar", StringComparison.Ordinal),
                StopWhenNoTaxOwed = job.Kind == "jar-literal",
                Tax = new TaxRules { Rate = job.Kind == "trend-untaxed" ? 0m : 0.312m },
                IgnoreFeesInGain = job.Setting.IgnoreFeesInGain,
                MaxCoinShare = 1m,
                TradeFrom = _from,
                SellEverythingAt = _to,
            };
            done[(job.Setting.Name, job.Coin, job.Daily, job.Kind)] = await Lab.RunAsync(catalog, config, job.Setting.OneTickSlip).ConfigureAwait(false);
        }).ConfigureAwait(false);

        StringBuilder csv = new("setting,coin,trend,version,times_before_tax,times_after_tax,tax_usdt,worst_fall_before,worst_fall_after,trades,winners,size_capped_fills\n");
        foreach ((Setting s, string c, bool d, string k) in jobs)
        {
            Outcome o = done[(s.Name, c, d, k)];
            csv.Append(CultureInfo.InvariantCulture, $"\"{s.Name}\",{c},{(d ? "daily-50" : "4h-200")},{k},{o.TimesBefore:F4},{o.TimesAfter:F4},{o.Tax:F2},{o.WorstFallBefore:F4},{o.WorstFallAfter:F4},{o.Trades},{o.Winners},{o.CappedFills}\n");
        }

        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "quick-test.csv"), csv.ToString()).ConfigureAwait(false);

        StringBuilder byYear = new("coin,trend,tax_year_start,profit_before_tax_usdt,tax_usdt\n");
        foreach (var job in jobs.Where(j => j.Setting == _settings[0] && j.Kind == "trend-taxed"))
        {
            foreach (TaxYear y in done[(job.Setting.Name, job.Coin, job.Daily, job.Kind)].Years)
            {
                byYear.Append(CultureInfo.InvariantCulture, $"{job.Coin},{(job.Daily ? "daily-50" : "4h-200")},{y.StartYear},{y.Profit:F2},{y.Tax:F2}\n");
            }
        }

        await File.WriteAllTextAsync(Path.Combine(output, "tax-years.csv"), byYear.ToString()).ConfigureAwait(false);

        foreach (Setting s in _settings)
        {
            var pairs = _coins.SelectMany(c => new[] { false, true }.Select(d => (c, d))).ToList();
            Outcome At((string c, bool d) p, string kind) => done[(s.Name, p.c, p.d, kind)];
            var years = pairs.SelectMany(p => At(p, "trend-taxed").Years).ToList();
            Console.WriteLine($"== {s.Name}");
            Console.WriteLine($"trend beat hold before tax: {pairs.Count(p => At(p, "trend-untaxed").EndBeforeTax > At(p, "hold").EndBeforeTax)} of {pairs.Count}");
            Console.WriteLine($"trend beat hold after tax:  {pairs.Count(p => At(p, "trend-taxed").EndAfterTax > At(p, "hold").EndAfterTax)} of {pairs.Count}");
            Console.WriteLine($"years with tax above profit: {years.Count(y => y.Tax > 0m && y.Tax > y.Profit)} of {years.Count}");
            foreach (string jar in new[] { "jar", "jar-literal" })
            {
                Console.WriteLine($"{jar}: beat hold after tax {pairs.Count(p => At(p, jar).EndAfterTax > At(p, "hold").EndAfterTax)}, smaller worst fall than trend {pairs.Count(p => At(p, jar).WorstFallAfter < At(p, "trend-taxed").WorstFallAfter)}, more money than trend {pairs.Count(p => At(p, jar).EndAfterTax > At(p, "trend-taxed").EndAfterTax)}, less tax than trend {pairs.Count(p => At(p, jar).Tax < At(p, "trend-taxed").Tax)} of {pairs.Count}");
            }
        }

        foreach (string c in _coins)
        {
            foreach (bool d in new[] { false, true })
            {
                Console.WriteLine($"pauses {c} {(d ? "daily" : "4h")}: " + string.Join("; ", done[(_settings[0].Name, c, d, "jar")].JarPauses.Select(w => $"{w.From:yyyy-MM-dd HH:mm}..{w.To:yyyy-MM-dd HH:mm} ({(w.To - w.From).TotalDays:F0}d)")));
            }
        }

        Console.WriteLine("coin trend | hold before/after | trend before/after | jar after | worst fall after tax: hold trend jar | trades | capped");
        foreach (string c in _coins)
        {
            foreach (bool d in new[] { false, true })
            {
                Outcome O(string kind) => done[(_settings[0].Name, c, d, kind)];
                Console.WriteLine($"{c,-4} {(d ? "daily" : "4h"),-5} | {O("hold").TimesBefore,6:F2} {O("hold").TimesAfter,6:F2} | {O("trend-untaxed").TimesBefore,6:F2} {O("trend-taxed").TimesAfter,6:F2} | {O("jar").TimesAfter,6:F2} | {O("hold").WorstFallAfter:P0} {O("trend-taxed").WorstFallAfter:P0} {O("jar").WorstFallAfter:P0} | {O("trend-untaxed").Trades} {O("jar").Trades} | {O("trend-taxed").CappedFills}");
            }
        }
    }
}
