using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Bytex.Adapters.Binance;
using Bytex.Adapters.Okx;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

string output = "./catalog";
string? cloneBinancePath = null;
string? manifestPath = null;
DateTimeOffset start = new(2022, 1, 1, 0, 0, 0, TimeSpan.Zero);
DateTimeOffset end = new(2026, 12, 20, 4, 0, 0, TimeSpan.Zero);
string[] coins = ["BTC", "ETH", "SOL", "XRP", "DOGE", "ADA", "AVAX", "LINK", "DOT", "LTC", "BCH", "AAVE"];

for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--output" && i + 1 < args.Length) { output = args[++i]; }
    else if (args[i] == "--clone-binance" && i + 1 < args.Length) { cloneBinancePath = args[++i]; }
    else if (args[i] == "--manifest" && i + 1 < args.Length) { manifestPath = args[++i]; }
    else if (args[i] == "--start" && i + 1 < args.Length) { start = DateTimeOffset.Parse(args[++i], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal); }
    else if (args[i] == "--end" && i + 1 < args.Length) { end = DateTimeOffset.Parse(args[++i], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal); }
    else if (args[i] == "--coins" && i + 1 < args.Length) { coins = args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); }
}

ILogger log = NullLogger.Instance;
MarketArchive archive = new(output);
UnixNanos startNs = UnixNanos.FromDateTimeOffset(start);
UnixNanos endNs = UnixNanos.FromDateTimeOffset(end);

List<Instrument> binanceInstruments = [];
List<Instrument> okxInstruments = [];

// 1. Load Binance USD-M Perpetuals (either cloned cleanly from an existing verified archive or fetched live).
MarketArchive? srcBinanceArchive = string.IsNullOrWhiteSpace(cloneBinancePath) ? null : new MarketArchive(cloneBinancePath);
BinanceHttp? binHttp = null;

try
{
    if (srcBinanceArchive is not null)
    {
        IReadOnlyList<Instrument> existingBin = srcBinanceArchive.Instruments(new Venue("BINANCE"));
        foreach (string coin in coins)
        {
            MarketKey key = MarketKey.Parse($"bx-market:v2/BINANCE/{coin}USDT-PERP");
            Instrument? inst = existingBin.FirstOrDefault(x => x.Id == key);
            if (inst is null)
            {
                throw new InvalidOperationException($"Binance instrument {key} not found in --clone-binance catalog '{cloneBinancePath}'.");
            }

            binanceInstruments.Add(inst);
        }

        Console.WriteLine($"Loaded {binanceInstruments.Count} Binance USD-M Perpetual instruments from local catalog '{cloneBinancePath}'.");
    }
    else
    {
        BinanceDataClientConfig perpCfg = new() { AccountType = BinanceAccountType.UsdMFutures };
        binHttp = new BinanceHttp(perpCfg, log);
        BinanceInstrumentProvider perpProvider = new(binHttp, BinanceAccountType.UsdMFutures, null, log);
        await perpProvider.LoadAllAsync(CancellationToken.None, new Dictionary<string, string> { ["quote"] = "USDT" });

        foreach (string coin in coins)
        {
            string raw = $"{coin}USDT";
            Instrument? perp = perpProvider.GetAll().FirstOrDefault(inst =>
                inst.InstrumentClass == InstrumentClass.Swap
                && !inst.IsInverse
                && string.Equals(inst.RawSymbol.Value, raw, StringComparison.OrdinalIgnoreCase));
            if (perp is null)
            {
                throw new InvalidOperationException($"Binance USD-M perpetual {raw} not found in exchangeInfo.");
            }

            binanceInstruments.Add(perp);
        }

        Console.WriteLine($"Loaded {binanceInstruments.Count} Binance USD-M Perpetual instruments live from exchangeInfo.");
    }

    // 2. Load OKX Perpetual Swaps (per-symbol LoadAsync loads exact position-tiers margin without querying all 477 contracts).
    OkxDataClientConfig okxCfg = new() { InstrumentType = OkxInstrumentType.Swap };
    using OkxHttp okxHttp = new(okxCfg, log, requireCredentials: false);
    OkxInstrumentProvider okxProvider = new(okxHttp, OkxInstrumentType.Swap, null, log);

    foreach (string coin in coins)
    {
        MarketKey okxKey = MarketKey.Parse($"bx-market:v2/OKX/{coin}-USDT-SWAP");
        await okxProvider.LoadAsync(okxKey, CancellationToken.None);
        Instrument? inst = okxProvider.GetAll().FirstOrDefault(x => x.Id == okxKey);
        if (inst is null)
        {
            throw new InvalidOperationException($"OKX perpetual swap {okxKey} not found via OkxInstrumentProvider.");
        }

        okxInstruments.Add(inst);
    }

    Console.WriteLine($"Loaded {okxInstruments.Count} OKX Perpetual Swap instruments with live position-tier margins.");

    await archive.WriteInstrumentsAsync([.. binanceInstruments, .. okxInstruments]);
    Console.WriteLine($"Stored {binanceInstruments.Count + okxInstruments.Count} dual-venue perpetual instruments.");

    // 3. Write Binance 4h bars + 8h funding rates.
    foreach (Instrument inst in binanceInstruments)
    {
        CandleSeries series = CandleSeries.Parse($"bx-candle:v2/BINANCE/{inst.Id.Symbol}/hour/4/last/provider");
        IReadOnlyList<Bar> bars;
        IReadOnlyList<FundingRateUpdate> funding;

        if (srcBinanceArchive is not null)
        {
            bars = await srcBinanceArchive.BarsAsync(series, startNs, endNs);
            funding = await srcBinanceArchive.FundingRatesAsync(inst.Id, startNs, endNs);
        }
        else
        {
            bars = await BinanceHistory.FetchBarsAsync(binHttp!, inst, series, start, end);
            funding = await BinanceHistory.FetchFundingRatesAsync(binHttp!, inst.Id, start, end);
        }

        await archive.WriteBarsAsync(bars);
        await archive.WriteFundingRatesAsync(funding);
        Console.WriteLine($"  BINANCE {inst.Id}: {bars.Count} 4h bars ({bars[0].EventTime.ToDateTimeUtc():yyyy-MM-dd} -> {bars[^1].EventTime.ToDateTimeUtc():yyyy-MM-dd}), {funding.Count} funding updates");
    }

    // 4. Fetch OKX 4h bars via OkxHistory + 2022-2026 OKX 8h funding via direct static CDN monthly ZIPs + REST tail.
    using HttpClient cdnHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    cdnHttp.DefaultRequestHeaders.UserAgent.ParseAdd("bytex-cross-venue-catalog/1.0");

    foreach (Instrument inst in okxInstruments)
    {
        CandleSeries series = CandleSeries.Parse($"bx-candle:v2/OKX/{inst.Id.Symbol}/hour/4/last/provider");
        IReadOnlyList<Bar> bars = await OkxHistory.FetchBarsAsync(okxHttp, inst, series, start, end);
        IReadOnlyList<FundingRateUpdate> funding = await FetchOkxFullFundingHistoryAsync(cdnHttp, okxHttp, inst.Id, start, end);

        await archive.WriteBarsAsync(bars);
        await archive.WriteFundingRatesAsync(funding);
        Console.WriteLine($"  OKX     {inst.Id}: {bars.Count} 4h bars ({bars[0].EventTime.ToDateTimeUtc():yyyy-MM-dd} -> {bars[^1].EventTime.ToDateTimeUtc():yyyy-MM-dd}), {funding.Count} funding updates");
    }

    // 5. Verify catalog integrity and write SHA-256 provenance manifest.
    IReadOnlyList<CatalogProblem> problems = archive.Check();
    Console.WriteLine($"Catalog check problems: {problems.Count}");
    if (problems.Count > 0)
    {
        foreach (CatalogProblem p in problems)
        {
            Console.Error.WriteLine($"  PROBLEM: {p.Kind} {p.Key} [{p.File}]: {p.Detail}");
        }

        return 1;
    }

    if (!string.IsNullOrWhiteSpace(manifestPath))
    {
        WriteSha256Manifest(output, manifestPath);
    }

    return 0;
}
finally
{
    binHttp?.Dispose();
}

static async Task<IReadOnlyList<FundingRateUpdate>> FetchOkxFullFundingHistoryAsync(
    HttpClient cdnHttp,
    OkxHttp okxHttp,
    MarketKey marketKey,
    DateTimeOffset start,
    DateTimeOffset end)
{
    string instId = marketKey.Symbol.Value; // e.g., BTC-USDT-SWAP
    long startMs = start.ToUnixTimeMilliseconds();
    long endMs = end.ToUnixTimeMilliseconds();
    SortedDictionary<long, decimal> byMs = new();

    // Walk every calendar month from start..end pulling OKX's official unauthenticated monthly funding ZIP archive.
    DateTimeOffset cursor = new(start.Year, start.Month, 1, 0, 0, 0, TimeSpan.Zero);
    DateTimeOffset lastMonth = new(end.Year, end.Month, 1, 0, 0, 0, TimeSpan.Zero);

    while (cursor <= lastMonth)
    {
        string ymCompact = cursor.ToString("yyyyMM", CultureInfo.InvariantCulture);
        string ymDash = cursor.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        string url = $"https://static.okx.com/cdn/okex/traderecords/swaprates/monthly/{ymCompact}/{instId}-fundingrates-{ymDash}.zip";

        using HttpResponseMessage resp = await cdnHttp.GetAsync(url);
        if (resp.IsSuccessStatusCode)
        {
            await using Stream zipStream = await resp.Content.ReadAsStreamAsync();
            using ZipArchive zip = new(zipStream, ZipArchiveMode.Read);
            foreach (ZipArchiveEntry entry in zip.Entries)
            {
                using StreamReader reader = new(entry.Open(), Encoding.UTF8);
                string? header = await reader.ReadLineAsync();
                if (header is null)
                {
                    continue;
                }

                while (await reader.ReadLineAsync() is { } line)
                {
                    if (string.IsNullOrWhiteSpace(line))
                    {
                        continue;
                    }

                    string[] parts = line.Split(',');
                    if (parts.Length < 3)
                    {
                        continue;
                    }

                    if (!string.Equals(parts[0].Trim(), instId, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (decimal.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal rate)
                        && long.TryParse(parts[2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long tsMs)
                        && tsMs >= startMs
                        && tsMs <= endMs)
                    {
                        byMs[tsMs] = rate;
                    }
                }
            }
        }
        else if (cursor < end.AddDays(-60))
        {
            throw new InvalidOperationException($"Failed to fetch OKX monthly funding archive {url}: HTTP {(int)resp.StatusCode}");
        }

        cursor = cursor.AddMonths(1);
    }

    // Stitch the recent tail (current partial month not yet packed into monthly ZIP) via OKX REST funding-rate-history.
    DateTimeOffset tailStart = end.AddDays(-45);
    if (tailStart < start)
    {
        tailStart = start;
    }

    IReadOnlyList<FundingRateUpdate> tail = await OkxHistory.FetchFundingRatesAsync(okxHttp, marketKey, tailStart, end);
    foreach (FundingRateUpdate u in tail)
    {
        long tsMs = u.EventTime.ToMilliseconds();
        if (tsMs >= startMs && tsMs <= endMs)
        {
            byMs[tsMs] = u.Rate;
        }
    }

    List<FundingRateUpdate> merged = new(byMs.Count);
    foreach ((long tsMs, decimal rate) in byMs)
    {
        UnixNanos ts = UnixNanos.FromMilliseconds(tsMs);
        merged.Add(new FundingRateUpdate(marketKey, rate, null, ts, ts));
    }

    return merged;
}

static void WriteSha256Manifest(string catalogRoot, string manifestPath)
{
    string[] files = Directory.GetFiles(catalogRoot, "*", SearchOption.AllDirectories)
        .OrderBy(f => Path.GetRelativePath(catalogRoot, f).Replace('\\', '/'), StringComparer.Ordinal)
        .ToArray();

    StringBuilder sb = new();
    foreach (string file in files)
    {
        byte[] hash = SHA256.HashData(File.ReadAllBytes(file));
        string rel = Path.GetRelativePath(catalogRoot, file).Replace('\\', '/');
        sb.Append(Convert.ToHexString(hash).ToLowerInvariant()).Append("  ").Append(rel).Append('\n');
    }

    string? dir = Path.GetDirectoryName(Path.GetFullPath(manifestPath));
    if (!string.IsNullOrWhiteSpace(dir))
    {
        Directory.CreateDirectory(dir);
    }

    File.WriteAllText(manifestPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    Console.WriteLine($"Wrote SHA-256 provenance manifest ({files.Length} files) -> {manifestPath}");
}
