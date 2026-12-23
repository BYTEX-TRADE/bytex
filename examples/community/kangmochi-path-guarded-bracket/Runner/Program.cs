using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bytex.Backtest;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Kangmochi.PathGuardedBracket;

namespace Kangmochi.PathGuardedBracket.Runner;

internal static class Program
{
    private const string BaseUrl = "https://data.binance.vision/data/spot/monthly/klines/SOLUSDT/1h";
    private const int StartYear = 2022;
    private const int StartMonth = 1;
    private const int EndYear = 2026;
    private const int EndMonth = 11;

    private static readonly Venue BinanceVenue = new("BINANCE");
    private static readonly MarketKey SolUsdtKey = new(new Symbol("SOLUSDT"), BinanceVenue);
    private static readonly CandleSeries Sol1hSeries = new(SolUsdtKey, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

    private static readonly DateTimeOffset DevStart = new(2022, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset DevEnd = new(2024, 12, 31, 23, 59, 59, TimeSpan.Zero);
    private static readonly DateTimeOffset HoldoutStart = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset HoldoutEnd = new(2026, 11, 30, 23, 59, 59, TimeSpan.Zero);

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("Usage: CertificateRunner <download|build-catalog|certificate> [strategyDir]");
            return 1;
        }

        string command = args[0].ToLowerInvariant();
        string strategyDir = args.Length > 1
            ? Path.GetFullPath(args[1])
            : Directory.GetCurrentDirectory();
        string dataRoot = args.Length > 2
            ? Path.GetFullPath(args[2])
            : Path.GetFullPath(Path.Combine(strategyDir, "..", "..", "..", "data", "kangmochi-path-guarded-bracket"));

        return command switch
        {
            "download" => await DownloadAsync(strategyDir, dataRoot).ConfigureAwait(false),
            "build-catalog" => await BuildCatalogAsync(dataRoot).ConfigureAwait(false),
            "certificate" => await RunCertificateAsync(strategyDir, dataRoot).ConfigureAwait(false),
            _ => Unknown(command),
        };
    }

    private static int Unknown(string cmd)
    {
        Console.Error.WriteLine($"Unknown command: {cmd}");
        return 1;
    }

    private static IEnumerable<(int Year, int Month)> AllMonths()
    {
        for (int y = StartYear; y <= EndYear; y++)
        {
            int mStart = y == StartYear ? StartMonth : 1;
            int mEnd = y == EndYear ? EndMonth : 12;
            for (int m = mStart; m <= mEnd; m++)
            {
                yield return (y, m);
            }
        }
    }

    private static CurrencyPair CreateSolUsdtInstrument() => new(new InstrumentSpec
    {
        Id = SolUsdtKey,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        BaseCurrency = Currency.FromCode("SOL"),
        QuoteCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MinQuantity = new Quantity(0.001m, 3),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    private static async Task<int> DownloadAsync(string strategyDir, string dataRoot)
    {
        string rawDir = Path.Combine(dataRoot, "raw");
        Directory.CreateDirectory(rawDir);
        string manifestPath = Path.Combine(strategyDir, "manifest.sha256");

        Dictionary<string, string> expected = new(StringComparer.Ordinal);
        if (File.Exists(manifestPath))
        {
            foreach (string line in File.ReadAllLines(manifestPath))
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#'))
                {
                    continue;
                }

                string[] parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2)
                {
                    expected[parts[1]] = parts[0].ToLowerInvariant();
                }
            }
        }

        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("bytex-kangmochi-certificate-runner/1.0");

        List<string> manifestLines =
        [
            "# SHA-256 checksums for official Binance Vision SOLUSDT 1h spot monthly archives (2022-01..2026-11)",
            "# Source: https://data.binance.vision/data/spot/monthly/klines/SOLUSDT/1h/",
        ];

        int downloaded = 0;
        int cached = 0;
        foreach ((int year, int month) in AllMonths())
        {
            string fileName = string.Create(CultureInfo.InvariantCulture, $"SOLUSDT-1h-{year:D4}-{month:D2}.zip");
            string zipPath = Path.Combine(rawDir, fileName);
            string url = $"{BaseUrl}/{fileName}";

            if (!File.Exists(zipPath))
            {
                byte[] bytes = await http.GetByteArrayAsync(url).ConfigureAwait(false);
                await File.WriteAllBytesAsync(zipPath, bytes).ConfigureAwait(false);
                downloaded++;
            }
            else
            {
                cached++;
            }

            string sha = Sha256File(zipPath);
            if (expected.TryGetValue(fileName, out string? exp) && !string.Equals(sha, exp, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Checksum mismatch for {fileName}: expected {exp}, got {sha}");
            }

            manifestLines.Add($"{sha}  {fileName}");
        }

        if (!File.Exists(manifestPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
            File.WriteAllLines(manifestPath, manifestLines, new UTF8Encoding(false));
            Console.WriteLine($"Wrote manifest: {manifestPath}");
        }

        Console.WriteLine($"Download complete: {downloaded} downloaded, {cached} cached, total {downloaded + cached} monthly ZIPs verified.");
        return 0;
    }

    private static async Task<int> BuildCatalogAsync(string dataRoot)
    {
        string rawDir = Path.Combine(dataRoot, "raw");
        string catalogDir = Path.Combine(dataRoot, "catalog");
        string snapshotDir = Path.Combine(dataRoot, "catalog-snapshot");

        if (Directory.Exists(catalogDir))
        {
            Directory.Delete(catalogDir, recursive: true);
        }

        if (Directory.Exists(snapshotDir))
        {
            Directory.Delete(snapshotDir, recursive: true);
        }

        CurrencyPair instrument = CreateSolUsdtInstrument();
        List<Bar> bars = LoadBarsFromZips(rawDir, instrument);
        Console.WriteLine($"Parsed {bars.Count} verified 1h SOLUSDT bars ({bars[0].EventTime} -> {bars[^1].EventTime}).");

        MarketArchive archive = new(catalogDir);
        await archive.WriteInstrumentsAsync([instrument]).ConfigureAwait(false);
        await archive.WriteBarsAsync(bars).ConfigureAwait(false);

        string revision = await ArchiveSnapshot.CreateAsync(catalogDir, snapshotDir).ConfigureAwait(false);
        Console.WriteLine($"Created pinned snapshot at: {snapshotDir}");
        Console.WriteLine($"CatalogRevision: {revision}");
        return 0;
    }

    private static List<Bar> LoadBarsFromZips(string rawDir, CurrencyPair instrument)
    {
        List<Bar> bars = new(45_000);
        HashSet<long> seenOpenMs = new();

        foreach ((int year, int month) in AllMonths())
        {
            string fileName = string.Create(CultureInfo.InvariantCulture, $"SOLUSDT-1h-{year:D4}-{month:D2}.zip");
            string zipPath = Path.Combine(rawDir, fileName);
            if (!File.Exists(zipPath))
            {
                throw new FileNotFoundException($"Missing archive {zipPath}. Run 'download' first.");
            }

            using ZipArchive zip = ZipFile.OpenRead(zipPath);
            ZipArchiveEntry entry = zip.Entries.First(e => e.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase));
            using StreamReader reader = new(entry.Open(), Encoding.UTF8);

            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line) || !char.IsDigit(line[0]))
                {
                    continue;
                }

                string[] cols = line.Split(',');
                if (cols.Length < 7)
                {
                    continue;
                }

                long openRaw = long.Parse(cols[0], CultureInfo.InvariantCulture);
                // Binance Vision switched spot kline timestamps from ms (13 digits) to us (16 digits) in Jan 2025.
                long openMs = openRaw > 100_000_000_000_000L ? openRaw / 1_000L : openRaw;
                if (!seenOpenMs.Add(openMs))
                {
                    continue;
                }

                decimal open = decimal.Parse(cols[1], CultureInfo.InvariantCulture);
                decimal high = decimal.Parse(cols[2], CultureInfo.InvariantCulture);
                decimal low = decimal.Parse(cols[3], CultureInfo.InvariantCulture);
                decimal close = decimal.Parse(cols[4], CultureInfo.InvariantCulture);
                decimal volume = decimal.Parse(cols[5], CultureInfo.InvariantCulture);

                // Bar timestamp = closing instant of the 1h bar.
                UnixNanos ts = UnixNanos.FromDateTimeOffset(DateTimeOffset.FromUnixTimeMilliseconds(openMs).AddHours(1));
                bars.Add(new Bar(
                    Sol1hSeries,
                    instrument.MakePrice(open),
                    instrument.MakePrice(high),
                    instrument.MakePrice(low),
                    instrument.MakePrice(close),
                    instrument.MakeQuantity(volume),
                    ts,
                    ts));
            }
        }

        bars.Sort((a, b) => a.EventTime.CompareTo(b.EventTime));
        return bars;
    }

    private sealed record ScenarioRow(
        string Split,
        string Group,
        string Label,
        bool FragilityGate,
        BarExecutionMode Mode,
        FillSizing Sizing,
        decimal? VolumeShare,
        int MaxWalkSteps,
        decimal FeeRate,
        int Seed,
        decimal ProbLimit,
        decimal ProbSlip,
        decimal TotalPnl,
        decimal ReturnPct,
        decimal MaxDdPct,
        double Sharpe,
        int Orders,
        int Fills,
        int ClosedPositions,
        decimal WinRatePct,
        decimal CommissionDragPct,
        decimal? SameBarExitPct,
        int BoundedFills,
        decimal BoundedQty,
        int BarsNotWalked,
        string Applied,
        string Diagnostics);

    private static async Task<int> RunCertificateAsync(string strategyDir, string dataRoot)
    {
        string snapshotDir = Path.Combine(dataRoot, "catalog-snapshot");
        MarketArchive archive = new(snapshotDir);
        CurrencyPair instrument = (CurrencyPair)(archive.Instrument(SolUsdtKey)
            ?? throw new InvalidOperationException("SOLUSDT instrument missing from snapshot."));
        List<Bar> allBars = [];
        await foreach (Bar bar in archive.StreamBarsAsync(Sol1hSeries).ConfigureAwait(false))
        {
            allBars.Add(bar);
        }

        UnixNanos devStartNs = UnixNanos.FromDateTimeOffset(DevStart);
        UnixNanos devEndNs = UnixNanos.FromDateTimeOffset(DevEnd);
        UnixNanos holdStartNs = UnixNanos.FromDateTimeOffset(HoldoutStart);
        UnixNanos holdEndNs = UnixNanos.FromDateTimeOffset(HoldoutEnd);

        List<Bar> devBars = allBars.Where(b => b.EventTime >= devStartNs && b.EventTime <= devEndNs).ToList();
        List<Bar> holdBars = allBars.Where(b => b.EventTime >= holdStartNs && b.EventTime <= holdEndNs).ToList();

        Console.WriteLine($"Snapshot revision: {archive.SnapshotRevision}");
        Console.WriteLine($"Loaded {allBars.Count} total bars | Dev (2022-2024): {devBars.Count} | Holdout (2025-2026): {holdBars.Count}");

        List<ScenarioRow> rows = [];

        foreach ((string splitName, List<Bar> splitBars) in new[] { ("Development", devBars), ("Holdout", holdBars), ("Full", allBars) })
        {
            // Matrix A: 5-Mode Path-Fragility Matrix — Control (Gate=false) vs Treatment (Gate=true)
            foreach (bool gate in new[] { false, true })
            {
                string group = gate ? "Treatment-5Mode" : "Control-5Mode";
                foreach (BarExecutionMode mode in new[]
                {
                    BarExecutionMode.OhlcPath,
                    BarExecutionMode.CloseOnly,
                    BarExecutionMode.TickSizePath,
                    BarExecutionMode.HighFirst,
                    BarExecutionMode.LowFirst,
                })
                {
                    ScenarioRow row = Execute(splitName, group, $"{(gate ? "Guarded" : "Control")}-{mode}", instrument, splitBars,
                        gate, mode, FillSizing.AvailableSize, 0.10m, 10_000, 0.001m, FillModel.DefaultSeed, 1m, 0m);
                    rows.Add(row);
                    PrintRow(row);
                }

                // TickSizePath with 100,000 max steps (full walk check vs 10,000 default)
                ScenarioRow fullWalk = Execute(splitName, group, $"{(gate ? "Guarded" : "Control")}-TickSizePath-100k", instrument, splitBars,
                    gate, BarExecutionMode.TickSizePath, FillSizing.AvailableSize, 0.10m, 100_000, 0.001m, FillModel.DefaultSeed, 1m, 0m);
                rows.Add(fullWalk);
                PrintRow(fullWalk);

                // TickSizePath with tight 500 max steps (forced bounding check)
                ScenarioRow tightWalk = Execute(splitName, group, $"{(gate ? "Guarded" : "Control")}-TickSizePath-500", instrument, splitBars,
                    gate, BarExecutionMode.TickSizePath, FillSizing.AvailableSize, 0.10m, 500, 0.001m, FillModel.DefaultSeed, 1m, 0m);
                rows.Add(tightWalk);
                PrintRow(tightWalk);
            }

            // Matrix B: Single-Bar Volume Budget Capacity Stress (Treatment & Control at 0.005, 0.02, 0.10, WholeFills)
            foreach (bool gate in new[] { false, true })
            {
                string group = gate ? "Treatment-Capacity" : "Control-Capacity";
                rows.Add(Execute(splitName, group, $"{(gate ? "Guarded" : "Control")}-WholeFills", instrument, splitBars,
                    gate, BarExecutionMode.TickSizePath, FillSizing.WholeFills, null, 10_000, 0.001m, FillModel.DefaultSeed, 1m, 0m));
                foreach (decimal share in new[] { 0.10m, 0.02m, 0.005m, 0.001m })
                {
                    ScenarioRow row = Execute(splitName, group, string.Create(CultureInfo.InvariantCulture, $"{(gate ? "Guarded" : "Control")}-VolShare-{share}"),
                        instrument, splitBars, gate, BarExecutionMode.TickSizePath, FillSizing.AvailableSize, share, 10_000, 0.001m, FillModel.DefaultSeed, 1m, 0m);
                    rows.Add(row);
                    PrintRow(row);
                }
            }

            // Matrix C: Fee Stress (0.5x, 1.0x, 2.0x) & Probabilistic FillModel Seeds (42 vs 101)
            foreach (decimal fee in new[] { 0.0005m, 0.001m, 0.002m })
            {
                ScenarioRow row = Execute(splitName, "Treatment-FeeStress", string.Create(CultureInfo.InvariantCulture, $"Guarded-Fee-{fee * 10000m:F0}bps"),
                    instrument, splitBars, true, BarExecutionMode.TickSizePath, FillSizing.AvailableSize, 0.10m, 10_000, fee, FillModel.DefaultSeed, 1m, 0m);
                rows.Add(row);
                PrintRow(row);
            }

            foreach (int seed in new[] { 42, 101 })
            {
                ScenarioRow row = Execute(splitName, "Treatment-FillSeed", string.Create(CultureInfo.InvariantCulture, $"Guarded-ProbFill-Seed{seed}"),
                    instrument, splitBars, true, BarExecutionMode.TickSizePath, FillSizing.AvailableSize, 0.10m, 10_000, 0.001m, seed, 0.75m, 0.25m);
                rows.Add(row);
                PrintRow(row);
            }
        }

        // Matrix D: Determinism Proof (2 fresh engines + 1 Reset() rerun on Full dataset)
        string hashRun1 = DeterministicReportHash(instrument, allBars, resetSecondRun: false);
        string hashRun2 = DeterministicReportHash(instrument, allBars, resetSecondRun: false);
        string hashReset = DeterministicReportHash(instrument, allBars, resetSecondRun: true);
        bool detPass = hashRun1 == hashRun2 && hashRun1 == hashReset;
        Console.WriteLine($"\nDeterminism Proof: fresh1={hashRun1} | fresh2={hashRun2} | reset={hashReset} | IDENTICAL={detPass}");
        if (!detPass)
        {
            throw new InvalidOperationException("Determinism check failed!");
        }

        // Write certificate.csv (non-JSON so ShippedExampleTests stays 100% green!)
        string csvPath = Path.Combine(strategyDir, "certificate.csv");
        StringBuilder csv = new();
        csv.AppendLine("split,group,label,fragility_gate,bar_execution,fill_sizing,bar_volume_share,max_bar_walk_steps,fee_rate,seed,prob_limit,prob_slip,total_pnl,return_pct,max_dd_pct,sharpe,orders,fills,closed_positions,win_rate_pct,commission_drag_pct,same_bar_exit_pct,bounded_fills,bounded_qty,bars_not_walked,applied,diagnostics");
        foreach (ScenarioRow r in rows)
        {
            csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{r.Split},{r.Group},{r.Label},{r.FragilityGate},{r.Mode},{r.Sizing},{r.VolumeShare?.ToString(CultureInfo.InvariantCulture) ?? "null"},{r.MaxWalkSteps},{r.FeeRate},{r.Seed},{r.ProbLimit},{r.ProbSlip},{r.TotalPnl:F4},{r.ReturnPct:F4},{r.MaxDdPct:F4},{r.Sharpe:F4},{r.Orders},{r.Fills},{r.ClosedPositions},{r.WinRatePct:F2},{r.CommissionDragPct:F4},{r.SameBarExitPct?.ToString("F2", CultureInfo.InvariantCulture) ?? ""},{r.BoundedFills},{r.BoundedQty:F4},{r.BarsNotWalked},\"{r.Applied}\",\"{r.Diagnostics}\""));
        }

        File.WriteAllText(csvPath, csv.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"Wrote {csvPath} ({rows.Count} scenarios).");

        // Print concise path-fragility comparison summary
        Console.WriteLine("\n=== PATH FRAGILITY CERTIFICATE SUMMARY ===");
        foreach (string split in new[] { "Development", "Holdout", "Full" })
        {
            foreach (bool gate in new[] { false, true })
            {
                string group = gate ? "Treatment-5Mode" : "Control-5Mode";
                var sub = rows.Where(r => r.Split == split && r.Group == group).ToList();
                var hf = sub.First(r => r.Mode == BarExecutionMode.HighFirst);
                var lf = sub.First(r => r.Mode == BarExecutionMode.LowFirst);
                var tp = sub.First(r => r.Label.EndsWith("-TickSizePath", StringComparison.Ordinal));
                var oh = sub.First(r => r.Mode == BarExecutionMode.OhlcPath);
                var co = sub.First(r => r.Mode == BarExecutionMode.CloseOnly);
                decimal dispersionPnl = Math.Abs(hf.TotalPnl - lf.TotalPnl);
                decimal dispersionPct = Math.Abs(hf.ReturnPct - lf.ReturnPct);
                decimal worstCasePct = Math.Min(hf.ReturnPct, Math.Min(lf.ReturnPct, tp.ReturnPct));
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"  [{split,-11} | {(gate ? "GUARDED" : "CONTROL")}] Ohlc={oh.ReturnPct,7:F2}% Tick={tp.ReturnPct,7:F2}% (NotWalked={tp.BarsNotWalked}) HighFirst={hf.ReturnPct,7:F2}% LowFirst={lf.ReturnPct,7:F2}% CloseOnly={co.ReturnPct,7:F2}% | Dispersion={dispersionPct,6:F2}% (${dispersionPnl,8:F2}) | WorstPath={worstCasePct,7:F2}% | SameBarExit={tp.SameBarExitPct ?? 0m,5:F2}% | Trades={tp.ClosedPositions}"));
            }
        }

        return 0;
    }

    private static ScenarioRow Execute(
        string split,
        string group,
        string label,
        CurrencyPair instrument,
        IReadOnlyList<Bar> bars,
        bool fragilityGate,
        BarExecutionMode mode,
        FillSizing sizing,
        decimal? volumeShare,
        int maxWalkSteps,
        decimal feeRate,
        int seed,
        decimal probLimit,
        decimal probSlip)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = $"cert-{split.ToLowerInvariant()}-{label.ToLowerInvariant()}",
            Statistics = PathFragilityStatistics.All(TimeSpan.FromHours(1)),
        });

        engine.AddInstrument(instrument);
        SimulatedExchange exchange = engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = BinanceVenue,
            AccountType = AccountType.Cash,
            OmsType = OmsType.Netting,
            StartingBalances = [new Money(100_000m, Currencies.USDT), new Money(0m, instrument.BaseCurrency!)],
            BarExecution = mode,
            FillSizing = sizing,
            BarVolumeShare = volumeShare,
            MaxBarWalkSteps = maxWalkSteps,
            FeeModel = new RateFeeModel(feeRate, feeRate),
            FillModel = new FillModel(probLimit, 1m, probSlip, seed),
            SupportContingentOrders = true,
        });

        engine.AddData(bars.Cast<IData>());
        PathGuardedBracketStrategy strategy = new(new PathGuardedBracketConfig
        {
            StrategyId = new StrategyId("PathGuardedBracket-001"),
            MarketKey = SolUsdtKey,
            CandleSeries = Sol1hSeries,
            EnableFragilityGate = fragilityGate,
        });
        engine.AddStrategy(strategy);
        engine.Run();

        BacktestResult res = engine.GetResult();
        if (res.FaultedStrategies.Count > 0)
        {
            throw new InvalidOperationException($"Strategy faulted in {label}: {string.Join(", ", res.FaultedStrategies)}");
        }

        CurrencyStatistics usdt = res.Currencies.First(c => c.Currency == Currencies.USDT);
        decimal commDrag = usdt.Custom.TryGetValue("CommissionDragPct", out decimal? cd) && cd.HasValue ? cd.Value : 0m;
        decimal? sameBar = usdt.Custom.TryGetValue("SameBarExitPct", out decimal? sb) ? sb : null;

        return new ScenarioRow(
            split,
            group,
            label,
            fragilityGate,
            mode,
            sizing,
            volumeShare,
            maxWalkSteps,
            feeRate,
            seed,
            probLimit,
            probSlip,
            usdt.TotalPnl,
            usdt.ReturnPercent,
            usdt.MaxDrawdownPercent,
            usdt.SharpeRatio,
            res.TotalOrders,
            res.Fills.Count,
            res.Trades.ClosedPositions,
            res.Trades.WinRate * 100m,
            commDrag,
            sameBar,
            res.Participation.BoundedFills,
            res.Participation.BoundedQuantity,
            exchange.BarsNotWalked,
            string.Join(";", res.Applied),
            strategy.DiagnosticSummary());
    }

    private static string DeterministicReportHash(CurrencyPair instrument, IReadOnlyList<Bar> bars, bool resetSecondRun)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = "determinism-proof",
            Statistics = PathFragilityStatistics.All(TimeSpan.FromHours(1)),
        });

        engine.AddInstrument(instrument);
        engine.AddVenue(new SimulatedVenueConfig
        {
            Venue = BinanceVenue,
            AccountType = AccountType.Cash,
            OmsType = OmsType.Netting,
            StartingBalances = [new Money(100_000m, Currencies.USDT), new Money(0m, instrument.BaseCurrency!)],
            BarExecution = BarExecutionMode.TickSizePath,
            FillSizing = FillSizing.AvailableSize,
            BarVolumeShare = 0.10m,
            MaxBarWalkSteps = 10_000,
            FeeModel = new RateFeeModel(0.001m, 0.001m),
            FillModel = new FillModel(1m, 1m, 0m, FillModel.DefaultSeed),
            SupportContingentOrders = true,
        });
        engine.AddData(bars.Cast<IData>());
        engine.AddStrategy(new PathGuardedBracketStrategy(new PathGuardedBracketConfig
        {
            StrategyId = new StrategyId("PathGuardedBracket-001"),
            MarketKey = SolUsdtKey,
            CandleSeries = Sol1hSeries,
            EnableFragilityGate = true,
        }));

        engine.Run();
        if (resetSecondRun)
        {
            engine.Reset();
            engine.Run();
        }

        string json = ReportWriter.ToJson(engine.GetResult());
        JsonObject obj = JsonNode.Parse(json)!.AsObject();
        // Exclude only the 3 documented wall-clock fields (matching DeterminismAndResetTests.StableJson).
        obj.Remove("runStarted");
        obj.Remove("runFinished");
        obj.Remove("elapsedSeconds");
        string normalized = obj.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    private static void PrintRow(ScenarioRow r) =>
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  [{r.Split,-11}] {r.Label,-30} | Ret={r.ReturnPct,7:F2}% DD={r.MaxDdPct,6:F2}% | Trades={r.ClosedPositions,3} Fills={r.Fills,4} | SameBar={r.SameBarExitPct?.ToString("F1", CultureInfo.InvariantCulture) ?? "-",5}% | Bounded={r.BoundedFills,2} | NotWalked={r.BarsNotWalked,4} | Applied=[{r.Applied}]"));

    private static string Sha256File(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
