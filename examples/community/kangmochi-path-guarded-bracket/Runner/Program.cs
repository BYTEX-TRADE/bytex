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
    private const int StartYear = 2022;
    private const int StartMonth = 1;
    private const int EndYear = 2026;
    private const int EndMonth = 11;

    private static readonly Venue BinanceVenue = new("BINANCE");
    private static readonly DateTimeOffset DevStart = new(2022, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset DevEnd = new(2024, 12, 31, 23, 59, 59, TimeSpan.Zero);
    private static readonly DateTimeOffset HoldoutStart = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);
    // Bars are stamped at candle close time; the final 2026-11 bar closes at 2026-12-01T00:00:00Z.
    private static readonly DateTimeOffset HoldoutEnd = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private sealed record AssetSpec(string SymbolName, string BaseCode, byte SizePrecision, decimal SizeIncrement);

    private static readonly AssetSpec SolSpec = new("SOLUSDT", "SOL", 3, 0.001m);
    private static readonly AssetSpec EthSpec = new("ETHUSDT", "ETH", 4, 0.0001m);
    private static readonly AssetSpec BtcSpec = new("BTCUSDT", "BTC", 5, 0.00001m);

    private static async Task<int> Main(string[] args)
    {
        if (args.Length == 0)
        {
            Console.WriteLine("Usage: CertificateRunner <download|build-catalog|dev-cadence|certificate> [strategyDir] [dataRoot]");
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
            "dev-cadence" => await RunDevCadenceCheckAsync(dataRoot).ConfigureAwait(false),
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

    private static CurrencyPair CreateInstrument(AssetSpec spec) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol(spec.SymbolName), BinanceVenue),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        BaseCurrency = Currency.FromCode(spec.BaseCode),
        QuoteCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = spec.SizePrecision,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(spec.SizeIncrement, spec.SizePrecision),
        MinQuantity = new Quantity(spec.SizeIncrement, spec.SizePrecision),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    private static CandleSeries SeriesFor(CurrencyPair instrument) =>
        new(instrument.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));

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
        http.DefaultRequestHeaders.UserAgent.ParseAdd("bytex-kangmochi-certificate-runner/1.2");

        List<string> manifestLines =
        [
            "# SHA-256 checksums for official Binance Vision SOLUSDT, ETHUSDT & BTCUSDT 1h spot monthly archives (2022-01..2026-11)",
            "# Source: https://data.binance.vision/data/spot/monthly/klines/<SYMBOL>/1h/",
        ];

        int downloaded = 0;
        int cached = 0;
        bool manifestUpdated = false;
        foreach (AssetSpec spec in new[] { SolSpec, EthSpec, BtcSpec })
        {
            string baseUrl = $"https://data.binance.vision/data/spot/monthly/klines/{spec.SymbolName}/1h";
            foreach ((int year, int month) in AllMonths())
            {
                string fileName = string.Create(CultureInfo.InvariantCulture, $"{spec.SymbolName}-1h-{year:D4}-{month:D2}.zip");
                string zipPath = Path.Combine(rawDir, fileName);
                string url = $"{baseUrl}/{fileName}";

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
                if (expected.TryGetValue(fileName, out string? exp))
                {
                    if (!string.Equals(sha, exp, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidDataException($"Checksum mismatch for {fileName}: expected {exp}, got {sha}");
                    }
                }
                else
                {
                    manifestUpdated = true;
                }

                manifestLines.Add($"{sha}  {fileName}");
            }
        }

        if (!File.Exists(manifestPath) || manifestUpdated)
        {
            File.WriteAllLines(manifestPath, manifestLines, new UTF8Encoding(false));
            Console.WriteLine($"Wrote/updated manifest: {manifestPath} ({manifestLines.Count - 2} archives).");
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

        CurrencyPair sol = CreateInstrument(SolSpec);
        CurrencyPair eth = CreateInstrument(EthSpec);
        CurrencyPair btc = CreateInstrument(BtcSpec);
        List<Bar> solBars = LoadBarsFromZips(rawDir, SolSpec, sol);
        List<Bar> ethBars = LoadBarsFromZips(rawDir, EthSpec, eth);
        List<Bar> btcBars = LoadBarsFromZips(rawDir, BtcSpec, btc);
        Console.WriteLine($"Parsed {solBars.Count} SOLUSDT, {ethBars.Count} ETHUSDT, and {btcBars.Count} BTCUSDT 1h bars.");

        MarketArchive archive = new(catalogDir);
        await archive.WriteInstrumentsAsync([sol, eth, btc]).ConfigureAwait(false);
        await archive.WriteBarsAsync(solBars).ConfigureAwait(false);
        await archive.WriteBarsAsync(ethBars).ConfigureAwait(false);
        await archive.WriteBarsAsync(btcBars).ConfigureAwait(false);

        string revision = await ArchiveSnapshot.CreateAsync(catalogDir, snapshotDir).ConfigureAwait(false);
        Console.WriteLine($"Created local snapshot at: {snapshotDir}");
        Console.WriteLine($"LocalSnapshotRevision (per-build GUID inventory): {revision}");
        return 0;
    }

    /// <summary>
    /// Development-ONLY (2022-2024) trade-count cadence check across P75 thresholds (never touches Holdout).
    /// </summary>
    private static async Task<int> RunDevCadenceCheckAsync(string dataRoot)
    {
        string snapshotDir = Path.Combine(dataRoot, "catalog-snapshot");
        MarketArchive archive = new(snapshotDir);
        MarketKey solKey = new(new Symbol(SolSpec.SymbolName), BinanceVenue);
        CurrencyPair solInst = (CurrencyPair)archive.Instrument(solKey)!;
        CandleSeries solSeries = SeriesFor(solInst);
        UnixNanos devStartNs = UnixNanos.FromDateTimeOffset(DevStart);
        UnixNanos devEndNs = UnixNanos.FromDateTimeOffset(DevEnd);

        List<Bar> devBars = [];
        await foreach (Bar bar in archive.StreamBarsAsync(solSeries).ConfigureAwait(false))
        {
            if (bar.EventTime >= devStartNs && bar.EventTime <= devEndNs)
            {
                devBars.Add(bar);
            }
        }

        Console.WriteLine($"=== DEVELOPMENT-ONLY ADAPTIVE RANGE-FLOOR GUARD CHECK (SOLUSDT 2022-2024, {devBars.Count} bars) ===");
        var basePresets = new (string Name, int Ema, int Lookback, decimal CompMax, decimal Sl, decimal Tp, int MaxHold)[]
        {
            ("W6a-E150-L12-C1.15-2.0/5.5-H96", 150, 12, 1.15m, 2.00m, 5.50m, 96),
            ("W6c-E150-L10-C1.15-1.75/5.0-H96", 150, 10, 1.15m, 1.75m, 5.00m, 96),
            ("W1-E200-L12-C1.35-1.8/5.0-H96",  200, 12, 1.35m, 1.80m, 5.00m, 96),
        };

        var guardSettings = new (string Tag, bool Rg, int ShockWin, decimal ShockMult, decimal LegMult)[]
        {
            ("Control   ", false,  8, 0.00m, 0.00m),
            ("AF-S8-1.00", true,   8, 1.00m, 1.80m),
            ("AF-S8-1.25", true,   8, 1.25m, 2.00m),
            ("AF-S8-1.50", true,   8, 1.50m, 2.25m),
            ("AF-S12-1.2", true,  12, 1.25m, 2.00m),
            ("AF-S24-1.2", true,  24, 1.25m, 2.00m),
        };

        foreach (var bp in basePresets)
        {
            Console.WriteLine($"--- Base {bp.Name} ---");
            foreach (var g in guardSettings)
            {
                PathGuardedBracketConfig makeCfg() => new()
                {
                    StrategyId = new StrategyId("PathGuardedBracket-001"),
                    MarketKey = solInst.Id,
                    CandleSeries = solSeries,
                    TrendEmaPeriod = bp.Ema,
                    FastAtrPeriod = 14,
                    SlowAtrPeriod = 50,
                    CompressionRatioMax = bp.CompMax,
                    BreakoutLookback = bp.Lookback,
                    EntryBufferAtr = 0.00m,
                    EntryLimitCapAtr = 0.35m,
                    StopAtrMultiple = bp.Sl,
                    TargetAtrMultiple = bp.Tp,
                    RiskPerTradeFraction = 0.005m,
                    MaxNotionalFraction = 0.35m,
                    EntryExpiryBars = 6,
                    MaxHoldBars = bp.MaxHold,
                    MaxDrawdownFraction = 0.30m,
                    RecentShockWindow = g.ShockWin,
                    EnableRangeFragilityGate = g.Rg,
                    EnableVolumeBudgetCap = true,
                    MinStopToRecentShockRange = g.ShockMult,
                    MinStopToMedianRange = g.LegMult,
                };

                var tick = ExecuteWithConfig("SOLUSDT", "Development", "Cadence", $"{bp.Name}-{g.Tag}", solInst, devBars,
                    makeCfg(), BarExecutionMode.TickSizePath, FillSizing.AvailableSize, 0.10m, 10_000, 0.001m, 0,
                    1m, 1m, 0m, FillModel.DefaultSeed);
                var hf = ExecuteWithConfig("SOLUSDT", "Development", "Cadence", $"{bp.Name}-{g.Tag}-HF", solInst, devBars,
                    makeCfg(), BarExecutionMode.HighFirst, FillSizing.AvailableSize, 0.10m, 10_000, 0.001m, 0,
                    1m, 1m, 0m, FillModel.DefaultSeed);
                var lf = ExecuteWithConfig("SOLUSDT", "Development", "Cadence", $"{bp.Name}-{g.Tag}-LF", solInst, devBars,
                    makeCfg(), BarExecutionMode.LowFirst, FillSizing.AvailableSize, 0.10m, 10_000, 0.001m, 0,
                    1m, 1m, 0m, FillModel.DefaultSeed);
                decimal disp = Math.Abs(hf.TotalPnl - lf.TotalPnl);
                decimal avgTrades = (hf.ClosedPositions + lf.ClosedPositions) / 2m;
                decimal dispPerTrade = avgTrades > 0m ? disp / avgTrades : 0m;
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"  {g.Tag} | DevTr={tick.ClosedPositions,3} (~5yr={tick.ClosedPositions * 59 / 36,4}) | Exp={tick.ExposurePct,5:F2}% | Tick={tick.ReturnPct,7:F2}% HF={hf.ReturnPct,7:F2}% LF={lf.ReturnPct,7:F2}% | DD={tick.MaxDdPct,5:F2}% | Sh={tick.Sharpe,5:F2} | Disp=${disp,8:F2} | D/Tr=${dispPerTrade,6:F2} | SB={tick.SameBarExitPct ?? 0m,4:F1}% | {tick.Diagnostics}"));
            }
        }

        return 0;
    }

    private static List<Bar> LoadBarsFromZips(string rawDir, AssetSpec spec, CurrencyPair instrument)
    {
        CandleSeries series = SeriesFor(instrument);
        List<Bar> bars = new(45_000);
        HashSet<long> seenOpenMs = new();

        foreach ((int year, int month) in AllMonths())
        {
            string fileName = string.Create(CultureInfo.InvariantCulture, $"{spec.SymbolName}-1h-{year:D4}-{month:D2}.zip");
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

                UnixNanos ts = UnixNanos.FromDateTimeOffset(DateTimeOffset.FromUnixTimeMilliseconds(openMs).AddHours(1));
                bars.Add(new Bar(
                    series,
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
        string Asset,
        string Split,
        string Group,
        string Label,
        bool RangeGate,
        bool VolCap,
        decimal ShockThreshold,
        BarExecutionMode Mode,
        FillSizing Sizing,
        decimal? VolumeShare,
        int MaxWalkSteps,
        decimal FeeRate,
        decimal ProbLimit,
        decimal ProbStop,
        decimal ProbSlip,
        int Seed,
        int LatencyMs,
        decimal TotalPnl,
        decimal ReturnPct,
        decimal MaxDdPct,
        double Sharpe,
        int Orders,
        int Fills,
        int ClosedPositions,
        int OpenPositions,
        decimal WinRatePct,
        decimal ExposurePct,
        double TradeTStat,
        decimal BootCiLowUsdt,
        decimal BootCiHighUsdt,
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
        PathGuardedBracketConfig defaults = new()
        {
            MarketKey = new MarketKey(new Symbol("SOLUSDT"), BinanceVenue),
            CandleSeries = new CandleSeries(new MarketKey(new Symbol("SOLUSDT"), BinanceVenue), new SamplingRule(1, SamplingMethod.Hour, PriceType.Last)),
        };

        List<ScenarioRow> rows = [];
        StringBuilder summaryLog = new();
        StringBuilder paretoLog = new();

        foreach (AssetSpec spec in new[] { SolSpec, EthSpec, BtcSpec })
        {
            MarketKey key = new(new Symbol(spec.SymbolName), BinanceVenue);
            CurrencyPair instrument = (CurrencyPair)(archive.Instrument(key)
                ?? throw new InvalidOperationException($"{spec.SymbolName} missing from snapshot."));
            CandleSeries series = SeriesFor(instrument);

            List<Bar> allBars = [];
            await foreach (Bar bar in archive.StreamBarsAsync(series).ConfigureAwait(false))
            {
                allBars.Add(bar);
            }

            UnixNanos devStartNs = UnixNanos.FromDateTimeOffset(DevStart);
            UnixNanos devEndNs = UnixNanos.FromDateTimeOffset(DevEnd);
            UnixNanos holdStartNs = UnixNanos.FromDateTimeOffset(HoldoutStart);
            UnixNanos holdEndNs = UnixNanos.FromDateTimeOffset(HoldoutEnd);

            List<Bar> devBars = allBars.Where(b => b.EventTime >= devStartNs && b.EventTime <= devEndNs).ToList();
            List<Bar> holdBars = allBars.Where(b => b.EventTime >= holdStartNs && b.EventTime <= holdEndNs).ToList();
            if (devBars.Count + holdBars.Count != allBars.Count)
            {
                throw new InvalidOperationException(
                    $"Split partition invariant violated for {spec.SymbolName}: Dev({devBars.Count}) + Holdout({holdBars.Count}) != Full({allBars.Count}).");
            }

            Console.WriteLine($"\n=== ASSET: {spec.SymbolName} (All={allBars.Count} | Dev={devBars.Count} | Holdout={holdBars.Count}) ===");
            foreach ((string splitName, List<Bar> splitBars) in new[] { ("Development", devBars), ("Holdout", holdBars), ("Full", allBars) })
            {
                (decimal bhRet, decimal bhDd) = ComputeBuyAndHold(splitBars);
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"  [Benchmark {spec.SymbolName} {splitName,-11}] Buy&Hold Return={bhRet,7:F2}% | MaxDD={bhDd,6:F2}%"));

                // Matrix A: 5-Mode Path-Fragility Matrix — Pure Control (Off,Off) vs Full Treatment (On,On)
                foreach ((bool rangeGate, bool volCap, string tag, string grp) in new[]
                {
                    (false, false, "Control", "Control-5Mode"),
                    (true, true, "Guarded", "Treatment-5Mode"),
                })
                {
                    List<ScenarioRow> fiveModes = [];
                    foreach (BarExecutionMode mode in new[]
                    {
                        BarExecutionMode.OhlcPath,
                        BarExecutionMode.CloseOnly,
                        BarExecutionMode.TickSizePath,
                        BarExecutionMode.HighFirst,
                        BarExecutionMode.LowFirst,
                    })
                    {
                        ScenarioRow row = Execute(spec.SymbolName, splitName, grp, $"{tag}-{mode}", instrument, series, splitBars,
                            rangeGate, volCap, mode, FillSizing.AvailableSize, 0.10m, 10_000, 0.001m, 0,
                            1m, 1m, 0m, FillModel.DefaultSeed, defaults.MinStopToRecentShockRange, defaults.MinStopToMedianRange);
                        rows.Add(row);
                        fiveModes.Add(row);
                        PrintRow(row);
                    }

                    decimal worstAll5 = fiveModes.Min(r => r.ReturnPct);
                    ScenarioRow hf = fiveModes.First(r => r.Mode == BarExecutionMode.HighFirst);
                    ScenarioRow lf = fiveModes.First(r => r.Mode == BarExecutionMode.LowFirst);
                    ScenarioRow tp = fiveModes.First(r => r.Mode == BarExecutionMode.TickSizePath);
                    ScenarioRow oh = fiveModes.First(r => r.Mode == BarExecutionMode.OhlcPath);
                    ScenarioRow co = fiveModes.First(r => r.Mode == BarExecutionMode.CloseOnly);
                    decimal worstIntrabar3 = Math.Min(hf.ReturnPct, Math.Min(lf.ReturnPct, tp.ReturnPct));
                    decimal dispPct = Math.Abs(hf.ReturnPct - lf.ReturnPct);
                    decimal dispUsd = Math.Abs(hf.TotalPnl - lf.TotalPnl);
                    decimal avgTrades = (hf.ClosedPositions + lf.ClosedPositions) / 2m;
                    decimal dispPerTrade = avgTrades > 0m ? dispUsd / avgTrades : 0m;

                    summaryLog.AppendLine(string.Create(CultureInfo.InvariantCulture,
                        $"  [{spec.SymbolName} | {splitName,-11} | {tag,-7}] Ohlc={oh.ReturnPct,7:F2}% Tick={tp.ReturnPct,7:F2}% HF={hf.ReturnPct,7:F2}% LF={lf.ReturnPct,7:F2}% Close={co.ReturnPct,7:F2}% | WorstAll5={worstAll5,7:F2}% | WorstIntrabar3={worstIntrabar3,7:F2}% | Disp={dispPct,5:F2}% (${dispUsd,8:F2}) | Disp/Tr=${dispPerTrade,6:F2} | Trades={tp.ClosedPositions,4} | Exp={tp.ExposurePct,5:F2}% | t={tp.TradeTStat,5:F2} | BootCI=[${tp.BootCiLowUsdt,6:F0},${tp.BootCiHighUsdt,6:F0}]"));
                }

                // Matrix B: Clean 2x2 Ablation at TickSizePath (RangeGate x VolCap)
                foreach ((bool rg, bool vc, string lbl) in new[]
                {
                    (true, false, "Ablation-RangeOnly"),
                    (false, true, "Ablation-VolCapOnly"),
                })
                {
                    ScenarioRow row = Execute(spec.SymbolName, splitName, "Ablation-2x2", lbl, instrument, series, splitBars,
                        rg, vc, BarExecutionMode.TickSizePath, FillSizing.AvailableSize, 0.10m, 10_000, 0.001m, 0,
                        1m, 1m, 0m, FillModel.DefaultSeed, defaults.MinStopToRecentShockRange, defaults.MinStopToMedianRange);
                    rows.Add(row);
                    PrintRow(row);
                }

                // Detailed capacity, walk-bound, fee-only, true adverse FillModel slippage, latency & Pareto curve on primary asset
                if (spec.SymbolName == SolSpec.SymbolName)
                {
                    // Gate-Threshold Pareto Curve (shows trade count vs per-trade dispersion across adaptive floor multiples)
                    foreach ((bool rg, decimal shockT, decimal legT, string pLbl) in new[]
                    {
                        (true, 0.75m, 1.50m, "Pareto-Floor-0.75"),
                        (true, 1.00m, 1.80m, "Pareto-Floor-1.00"),
                        (true, 1.50m, 2.25m, "Pareto-Floor-1.50"),
                    })
                    {
                        var pTick = Execute(spec.SymbolName, splitName, "Pareto-Threshold", pLbl, instrument, series, splitBars,
                            rg, true, BarExecutionMode.TickSizePath, FillSizing.AvailableSize, 0.10m, 10_000, 0.001m, 0,
                            1m, 1m, 0m, FillModel.DefaultSeed, shockT, legT);
                        var pHf = Execute(spec.SymbolName, splitName, "Pareto-Threshold", $"{pLbl}-HF", instrument, series, splitBars,
                            rg, true, BarExecutionMode.HighFirst, FillSizing.AvailableSize, 0.10m, 10_000, 0.001m, 0,
                            1m, 1m, 0m, FillModel.DefaultSeed, shockT, legT);
                        var pLf = Execute(spec.SymbolName, splitName, "Pareto-Threshold", $"{pLbl}-LF", instrument, series, splitBars,
                            rg, true, BarExecutionMode.LowFirst, FillSizing.AvailableSize, 0.10m, 10_000, 0.001m, 0,
                            1m, 1m, 0m, FillModel.DefaultSeed, shockT, legT);
                        rows.Add(pTick);
                        rows.Add(pHf);
                        rows.Add(pLf);
                        decimal dUsd = Math.Abs(pHf.TotalPnl - pLf.TotalPnl);
                        decimal dPerTr = (pHf.ClosedPositions + pLf.ClosedPositions) > 0
                            ? dUsd / ((pHf.ClosedPositions + pLf.ClosedPositions) / 2m)
                            : 0m;
                        paretoLog.AppendLine(string.Create(CultureInfo.InvariantCulture,
                            $"  [SOL {splitName,-11} | {pLbl,-16}] Trades={pTick.ClosedPositions,4} | Exp={pTick.ExposurePct,5:F2}% | TickRet={pTick.ReturnPct,7:F2}% | DD={pTick.MaxDdPct,5:F2}% | Disp=${dUsd,8:F2} | Disp/Tr=${dPerTr,6:F2}"));
                    }

                    foreach (int maxSteps in new[] { 500, 100_000 })
                    {
                        rows.Add(Execute(spec.SymbolName, splitName, "WalkBound", $"Control-Tick-{maxSteps}", instrument, series, splitBars,
                            false, false, BarExecutionMode.TickSizePath, FillSizing.AvailableSize, 0.10m, maxSteps, 0.001m, 0,
                            1m, 1m, 0m, FillModel.DefaultSeed, defaults.MinStopToRecentShockRange, defaults.MinStopToMedianRange));
                        rows.Add(Execute(spec.SymbolName, splitName, "WalkBound", $"Guarded-Tick-{maxSteps}", instrument, series, splitBars,
                            true, true, BarExecutionMode.TickSizePath, FillSizing.AvailableSize, 0.10m, maxSteps, 0.001m, 0,
                            1m, 1m, 0m, FillModel.DefaultSeed, defaults.MinStopToRecentShockRange, defaults.MinStopToMedianRange));
                    }

                    foreach (bool guarded in new[] { false, true })
                    {
                        string grp = guarded ? "Treatment-Capacity" : "Control-Capacity";
                        string pfx = guarded ? "Guarded" : "Control";
                        rows.Add(Execute(spec.SymbolName, splitName, grp, $"{pfx}-WholeFills", instrument, series, splitBars,
                            guarded, guarded, BarExecutionMode.TickSizePath, FillSizing.WholeFills, null, 10_000, 0.001m, 0,
                            1m, 1m, 0m, FillModel.DefaultSeed, defaults.MinStopToRecentShockRange, defaults.MinStopToMedianRange));
                        foreach (decimal share in new[] { 0.02m, 0.005m, 0.001m })
                        {
                            ScenarioRow capRow = Execute(spec.SymbolName, splitName, grp,
                                string.Create(CultureInfo.InvariantCulture, $"{pfx}-VolShare-{share}"),
                                instrument, series, splitBars, guarded, guarded, BarExecutionMode.TickSizePath,
                                FillSizing.AvailableSize, share, 10_000, 0.001m, 0,
                                1m, 1m, 0m, FillModel.DefaultSeed, defaults.MinStopToRecentShockRange, defaults.MinStopToMedianRange);
                            rows.Add(capRow);
                            PrintRow(capRow);
                        }
                    }

                    // Fee-Only Stress (explicitly zero slippage)
                    foreach (decimal fee in new[] { 0.0005m, 0.002m, 0.003m })
                    {
                        ScenarioRow feeRow = Execute(spec.SymbolName, splitName, "Treatment-FeeOnly",
                            string.Create(CultureInfo.InvariantCulture, $"Guarded-FeeOnly-{fee * 10000m:F0}bps"),
                            instrument, series, splitBars, true, true, BarExecutionMode.TickSizePath,
                            FillSizing.AvailableSize, 0.10m, 10_000, fee, 0,
                            1m, 1m, 0m, FillModel.DefaultSeed, defaults.MinStopToRecentShockRange, defaults.MinStopToMedianRange);
                        rows.Add(feeRow);
                        PrintRow(feeRow);
                    }

                    // TRUE Engine FillModel Adverse Slippage & Strict-Touch Stress — ISOLATED channels + combined
                    foreach ((string sLbl, decimal pLim, decimal pStop, decimal pSlip, int seed) in new[]
                    {
                        ("Guarded-StopSlipOnly",         1m,    0m,    0m,    FillModel.DefaultSeed),
                        ("Guarded-MarketSlipOnly",       1m,    1m,    1m,    FillModel.DefaultSeed),
                        ("Guarded-StrictTouchOnly",      0m,    1m,    0m,    FillModel.DefaultSeed),
                        ("Guarded-StopSlip-1Tick",       1m,    0m,    1m,    FillModel.DefaultSeed),
                        ("Guarded-StrictTouch-StopSlip", 0m,    0m,    1m,    FillModel.DefaultSeed),
                        ("Guarded-ProbStopSlip-Seed42",  0.50m, 0.50m, 0.50m, 42),
                        ("Guarded-ProbStopSlip-Seed101", 0.50m, 0.50m, 0.50m, 101),
                    })
                    {
                        ScenarioRow slipRow = Execute(spec.SymbolName, splitName, "Treatment-AdverseSlippage", sLbl,
                            instrument, series, splitBars, true, true, BarExecutionMode.TickSizePath,
                            FillSizing.AvailableSize, 0.10m, 10_000, 0.001m, 0,
                            probLimit: pLim, probStop: pStop, probSlip: pSlip, seed,
                            defaults.MinStopToRecentShockRange, defaults.MinStopToMedianRange);
                        rows.Add(slipRow);
                        PrintRow(slipRow);
                    }

                    // Execution Latency Stress (500ms, 2000ms)
                    foreach (int latMs in new[] { 500, 2000 })
                    {
                        ScenarioRow latRow = Execute(spec.SymbolName, splitName, "Treatment-Latency",
                            string.Create(CultureInfo.InvariantCulture, $"Guarded-Latency-{latMs}ms"),
                            instrument, series, splitBars, true, true, BarExecutionMode.TickSizePath,
                            FillSizing.AvailableSize, 0.10m, 10_000, 0.001m, latMs,
                            1m, 1m, 0m, FillModel.DefaultSeed, defaults.MinStopToRecentShockRange, defaults.MinStopToMedianRange);
                        rows.Add(latRow);
                        PrintRow(latRow);
                    }
                }
            }
        }

        // Determinism Proof on primary SOLUSDT Full dataset
        MarketKey solKey = new(new Symbol(SolSpec.SymbolName), BinanceVenue);
        CurrencyPair solInst = (CurrencyPair)archive.Instrument(solKey)!;
        CandleSeries solSeries = SeriesFor(solInst);
        List<Bar> solAllBars = [];
        await foreach (Bar bar in archive.StreamBarsAsync(solSeries).ConfigureAwait(false))
        {
            solAllBars.Add(bar);
        }

        string hashRun1 = DeterministicReportHash(solInst, solSeries, solAllBars, resetSecondRun: false);
        string hashRun2 = DeterministicReportHash(solInst, solSeries, solAllBars, resetSecondRun: false);
        string hashReset = DeterministicReportHash(solInst, solSeries, solAllBars, resetSecondRun: true);
        if (hashRun1 != hashRun2 || hashRun1 != hashReset)
        {
            throw new InvalidOperationException("Determinism check failed!");
        }

        string csvPath = Path.Combine(strategyDir, "certificate.csv");
        StringBuilder csv = new();
        csv.AppendLine("asset,split,group,label,range_gate,vol_cap,shock_threshold,bar_execution,fill_sizing,bar_volume_share,max_bar_walk_steps,fee_rate,prob_limit,prob_stop,prob_slip,seed,latency_ms,total_pnl,return_pct,max_dd_pct,sharpe,orders,fills,closed_positions,open_positions,win_rate_pct,exposure_pct,trade_t_stat,boot_ci_low_usdt,boot_ci_high_usdt,commission_drag_pct,same_bar_exit_pct,bounded_fills,bounded_qty,bars_not_walked,applied,diagnostics");
        foreach (ScenarioRow r in rows)
        {
            csv.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"{r.Asset},{r.Split},{r.Group},{r.Label},{r.RangeGate},{r.VolCap},{r.ShockThreshold:F2},{r.Mode},{r.Sizing},{r.VolumeShare?.ToString(CultureInfo.InvariantCulture) ?? "null"},{r.MaxWalkSteps},{r.FeeRate},{r.ProbLimit},{r.ProbStop},{r.ProbSlip},{r.Seed},{r.LatencyMs},{r.TotalPnl:F4},{r.ReturnPct:F4},{r.MaxDdPct:F4},{r.Sharpe:F4},{r.Orders},{r.Fills},{r.ClosedPositions},{r.OpenPositions},{r.WinRatePct:F2},{r.ExposurePct:F4},{r.TradeTStat:F4},{r.BootCiLowUsdt:F2},{r.BootCiHighUsdt:F2},{r.CommissionDragPct:F4},{r.SameBarExitPct?.ToString("F2", CultureInfo.InvariantCulture) ?? ""},{r.BoundedFills},{r.BoundedQty:F4},{r.BarsNotWalked},\"{r.Applied}\",\"{r.Diagnostics}\""));
        }

        File.WriteAllText(csvPath, csv.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"\nDeterminism Proof: fresh1 == fresh2 == reset == {hashRun1} (IDENTICAL=True)");
        Console.WriteLine($"Wrote {csvPath} ({rows.Count} scenarios).");
        Console.WriteLine("\n=== PATH FRAGILITY CERTIFICATE SUMMARY (ALL 5 MODES + PER-TRADE DISPERSION + CROSS-ASSET) ===");
        Console.Write(summaryLog.ToString());
        Console.WriteLine("\n=== GATE-THRESHOLD PARETO CURVE (SOLUSDT) ===");
        Console.Write(paretoLog.ToString());
        return 0;
    }

    private static (decimal ReturnPct, decimal MaxDdPct) ComputeBuyAndHold(IReadOnlyList<Bar> bars)
    {
        if (bars.Count < 2)
        {
            return (0m, 0m);
        }

        decimal start = bars[0].Close.Value;
        decimal end = bars[^1].Close.Value;
        decimal peak = start;
        decimal maxDd = 0m;
        foreach (Bar b in bars)
        {
            decimal px = b.Close.Value;
            if (px > peak)
            {
                peak = px;
            }

            if (peak > 0m)
            {
                decimal dd = (peak - px) / peak * 100m;
                if (dd > maxDd)
                {
                    maxDd = dd;
                }
            }
        }

        decimal ret = start > 0m ? (end - start) / start * 100m : 0m;
        return (ret, maxDd);
    }

    private static (double TStat, decimal BootLow, decimal BootHigh) ComputeTradeInference(IReadOnlyList<PositionReportRow> positions)
    {
        List<decimal> pnls = positions.Where(p => p.TsClosed is not null).Select(p => p.RealizedPnl.Amount).ToList();
        int n = pnls.Count;
        if (n < 2)
        {
            return (0d, 0m, 0m);
        }

        double mean = (double)pnls.Average();
        double variance = pnls.Sum(x => Math.Pow((double)x - mean, 2)) / (n - 1);
        double sd = Math.Sqrt(variance);
        double tStat = sd > 0d ? mean / (sd / Math.Sqrt(n)) : 0d;

        Random rng = new(42);
        const int resamples = 1_000;
        decimal[] means = new decimal[resamples];
        for (int b = 0; b < resamples; b++)
        {
            decimal sum = 0m;
            for (int i = 0; i < n; i++)
            {
                sum += pnls[rng.Next(n)];
            }

            means[b] = sum / n;
        }

        Array.Sort(means);
        return (tStat, means[(int)(resamples * 0.025)], means[(int)(resamples * 0.975)]);
    }

    private static ScenarioRow Execute(
        string asset,
        string split,
        string group,
        string label,
        CurrencyPair instrument,
        CandleSeries series,
        IReadOnlyList<Bar> bars,
        bool rangeGate,
        bool volCap,
        BarExecutionMode mode,
        FillSizing sizing,
        decimal? volumeShare,
        int maxWalkSteps,
        decimal feeRate,
        int latencyMs,
        decimal probLimit,
        decimal probStop,
        decimal probSlip,
        int seed,
        decimal shockThreshold,
        decimal legThreshold)
    {
        PathGuardedBracketConfig config = new()
        {
            StrategyId = new StrategyId("PathGuardedBracket-001"),
            MarketKey = instrument.Id,
            CandleSeries = series,
            EnableRangeFragilityGate = rangeGate,
            EnableVolumeBudgetCap = volCap,
            MinStopToRecentShockRange = shockThreshold,
            MinStopToMedianRange = legThreshold,
        };
        return ExecuteWithConfig(asset, split, group, label, instrument, bars, config, mode, sizing, volumeShare, maxWalkSteps, feeRate, latencyMs, probLimit, probStop, probSlip, seed);
    }

    private static ScenarioRow ExecuteWithConfig(
        string asset,
        string split,
        string group,
        string label,
        CurrencyPair instrument,
        IReadOnlyList<Bar> bars,
        PathGuardedBracketConfig config,
        BarExecutionMode mode,
        FillSizing sizing,
        decimal? volumeShare,
        int maxWalkSteps,
        decimal feeRate,
        int latencyMs,
        decimal probLimit,
        decimal probStop,
        decimal probSlip,
        int seed)
    {
        using BacktestEngine engine = new(new BacktestEngineConfig
        {
            RunId = $"cert-{asset.ToLowerInvariant()}-{split.ToLowerInvariant()}-{label.ToLowerInvariant()}",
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
            FeeModel = new PercentFeeModel(feeRate),
            FillModel = new FillModel(probLimit, probStop, probSlip, seed),
            LatencyModel = latencyMs > 0 ? LatencyModel.Uniform(TimeSpan.FromMilliseconds(latencyMs)) : LatencyModel.Zero,
            SupportContingentOrders = true,
        });

        engine.AddData(bars.Cast<IData>());
        PathGuardedBracketStrategy strategy = new(config);
        engine.AddStrategy(strategy);
        engine.Run();

        BacktestResult res = engine.GetResult();
        if (res.FaultedStrategies.Count > 0)
        {
            throw new InvalidOperationException($"Strategy faulted in {label}: {string.Join(", ", res.FaultedStrategies)}");
        }

        bool extremeStress = latencyMs > 0 || (volumeShare is { } vs && vs <= 0.001m);
        if (!extremeStress && res.Trades.OpenPositions != 0)
        {
            throw new InvalidOperationException($"Terminal flattening invariant failed in {label}: {res.Trades.OpenPositions} open positions.");
        }

        if (extremeStress && res.Trades.OpenPositions > 1)
        {
            throw new InvalidOperationException($"Unexpected open positions under stress in {label}: {res.Trades.OpenPositions}");
        }

        CurrencyStatistics usdt = res.Currencies.First(c => c.Currency == Currencies.USDT);
        decimal commDrag = usdt.Custom.TryGetValue("CommissionDragPct", out decimal? cd) && cd.HasValue ? cd.Value : 0m;
        decimal? sameBar = usdt.Custom.TryGetValue("SameBarExitPct", out decimal? sb) ? sb : null;
        double totalHoldHours = res.Positions.Where(p => p.Duration.HasValue).Sum(p => p.Duration!.Value.TotalHours);
        decimal exposurePct = bars.Count > 0 ? Math.Round((decimal)(totalHoldHours / bars.Count * 100d), 4) : 0m;
        (double tStat, decimal ciLow, decimal ciHigh) = ComputeTradeInference(res.Positions);

        return new ScenarioRow(
            asset,
            split,
            group,
            label,
            config.EnableRangeFragilityGate,
            config.EnableVolumeBudgetCap,
            config.EnableRangeFragilityGate ? config.MinStopToRecentShockRange : 0m,
            mode,
            sizing,
            volumeShare,
            maxWalkSteps,
            feeRate,
            probLimit,
            probStop,
            probSlip,
            seed,
            latencyMs,
            usdt.TotalPnl,
            usdt.ReturnPercent,
            usdt.MaxDrawdownPercent,
            usdt.SharpeRatio,
            res.TotalOrders,
            res.Fills.Count,
            res.Trades.ClosedPositions,
            res.Trades.OpenPositions,
            res.Trades.WinRate * 100m,
            exposurePct,
            tStat,
            ciLow,
            ciHigh,
            commDrag,
            sameBar,
            res.Participation.BoundedFills,
            res.Participation.BoundedQuantity,
            exchange.BarsNotWalked,
            string.Join(";", res.Applied),
            strategy.DiagnosticSummary());
    }

    private static string DeterministicReportHash(CurrencyPair instrument, CandleSeries series, IReadOnlyList<Bar> bars, bool resetSecondRun)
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
            FeeModel = new PercentFeeModel(0.001m),
            FillModel = new FillModel(1m, 1m, 0m, FillModel.DefaultSeed),
            SupportContingentOrders = true,
        });
        engine.AddData(bars.Cast<IData>());
        engine.AddStrategy(new PathGuardedBracketStrategy(new PathGuardedBracketConfig
        {
            StrategyId = new StrategyId("PathGuardedBracket-001"),
            MarketKey = instrument.Id,
            CandleSeries = series,
            EnableRangeFragilityGate = true,
            EnableVolumeBudgetCap = true,
        }));

        engine.Run();
        if (resetSecondRun)
        {
            engine.Reset();
            engine.Run();
        }

        string json = ReportWriter.ToJson(engine.GetResult());
        JsonObject obj = JsonNode.Parse(json)!.AsObject();
        obj.Remove("runStarted");
        obj.Remove("runFinished");
        obj.Remove("elapsedSeconds");
        string normalized = obj.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    private static void PrintRow(ScenarioRow r) =>
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"  [{r.Asset} {r.Split,-11}] {r.Label,-28} | Ret={r.ReturnPct,7:F2}% DD={r.MaxDdPct,6:F2}% | Trades={r.ClosedPositions,4} (Open={r.OpenPositions}) | Exp={r.ExposurePct,5:F2}% | SameBar={r.SameBarExitPct?.ToString("F1", CultureInfo.InvariantCulture) ?? "-",5}% | Bounded={r.BoundedFills,3} | NotWalked={r.BarsNotWalked,4}"));

    private static string Sha256File(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
