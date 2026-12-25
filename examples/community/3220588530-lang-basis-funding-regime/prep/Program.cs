using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Bytex.Community.BasisFundingRegime.Prep;

internal static class Program
{
    private const string BinanceVisionBase = "https://data.binance.vision/data";
    private const long HourMillis = 3_600_000L;
    private const long MicrosecondThreshold = 1_000_000_000_000_000L;

    private static readonly Venue Binance = new("BINANCE");

    private static readonly AssetSpec[] Assets =
    [
        new("BTCUSDT", Currencies.BTC, PricePrecision: 2, PriceIncrement: 0.10m, SizePrecision: 3, SizeIncrement: 0.001m, MinQty: 0.001m, MinNotional: 100m),
        new("ETHUSDT", Currencies.ETH, PricePrecision: 2, PriceIncrement: 0.01m, SizePrecision: 3, SizeIncrement: 0.001m, MinQty: 0.001m, MinNotional: 20m),
        new("SOLUSDT", Currencies.SOL, PricePrecision: 2, PriceIncrement: 0.01m, SizePrecision: 2, SizeIncrement: 0.01m, MinQty: 0.01m, MinNotional: 5m),
    ];

    private static async Task<int> Main(string[] args)
    {
        string catalogDir = "./catalog-basis-funding";
        string cacheDir = "./catalog-basis-funding-raw";
        string startYm = "2024-01";
        string endYm = "2026-11";
        string? writeManifest = null;
        string? verifyManifest = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--catalog":
                    catalogDir = RequireArg(args, ref i, "--catalog");
                    break;
                case "--raw":
                    cacheDir = RequireArg(args, ref i, "--raw");
                    break;
                case "--start":
                    startYm = RequireArg(args, ref i, "--start");
                    break;
                case "--end":
                    endYm = RequireArg(args, ref i, "--end");
                    break;
                case "--write-manifest":
                    writeManifest = RequireArg(args, ref i, "--write-manifest");
                    break;
                case "--verify-manifest":
                    verifyManifest = RequireArg(args, ref i, "--verify-manifest");
                    break;
                default:
                    Console.Error.WriteLine($"Unknown argument: {args[i]}");
                    return 2;
            }
        }

        List<(int Year, int Month)> months = ExpandMonths(startYm, endYm);
        Directory.CreateDirectory(cacheDir);
        if (Directory.Exists(catalogDir))
        {
            Directory.Delete(catalogDir, recursive: true);
        }

        Directory.CreateDirectory(catalogDir);

        Dictionary<string, string>? expectedManifest = verifyManifest is null
            ? null
            : LoadManifest(verifyManifest);

        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(45) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("BytexBasisFundingPrep/1.0");

        List<DownloadItem> items = BuildDownloadList(months);
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Preparing {items.Count} official Binance Vision archives ({startYm} to {endYm}) into {Path.GetFullPath(catalogDir)}"));

        Dictionary<string, string> hashes = await DownloadAndVerifyAllAsync(http, items, cacheDir, expectedManifest).ConfigureAwait(false);

        if (writeManifest is not null)
        {
            WriteManifest(writeManifest, hashes);
            Console.WriteLine($"Wrote SHA-256 manifest ({hashes.Count} entries) to {writeManifest}");
        }

        MarketArchive catalog = new(catalogDir);
        List<Instrument> instruments = BuildInstruments();
        await catalog.WriteInstrumentsAsync(instruments).ConfigureAwait(false);

        Dictionary<MarketKey, Instrument> instrumentMap = instruments.ToDictionary(x => x.Id);

        foreach (AssetSpec asset in Assets)
        {
            MarketKey perpKey = new(new Symbol(asset.RawSymbol + "-PERP"), Binance);
            MarketKey spotKey = new(new Symbol(asset.RawSymbol), Binance);
            CandleSeries perpSeries = new(perpKey, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last), CandleOrigin.Provider);
            CandleSeries spotSeries = new(spotKey, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last), CandleOrigin.Provider);

            List<Bar> perpBars = ParseBars(
                items.Where(x => x.Asset == asset.RawSymbol && x.Kind == FeedKind.PerpKline),
                cacheDir,
                instrumentMap[perpKey],
                perpSeries);

            List<Bar> spotBars = ParseBars(
                items.Where(x => x.Asset == asset.RawSymbol && x.Kind == FeedKind.SpotKline),
                cacheDir,
                instrumentMap[spotKey],
                spotSeries);

            List<FundingRateUpdate> funding = ParseFunding(
                items.Where(x => x.Asset == asset.RawSymbol && x.Kind == FeedKind.Funding),
                cacheDir,
                perpKey);

            await catalog.WriteBarsAsync(perpBars).ConfigureAwait(false);
            await catalog.WriteBarsAsync(spotBars).ConfigureAwait(false);
            await catalog.WriteFundingRatesAsync(funding).ConfigureAwait(false);

            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"  {asset.RawSymbol}: perpBars={perpBars.Count}, spotBars={spotBars.Count}, fundingRates={funding.Count}, span={perpBars[0].EventTime.ToDateTimeOffset():yyyy-MM-dd HH:mm}Z..{perpBars[^1].EventTime.ToDateTimeOffset():yyyy-MM-dd HH:mm}Z"));
        }

        Console.WriteLine("Catalog preparation complete.");
        return 0;
    }

    private static string RequireArg(string[] args, ref int index, string flag)
    {
        if (index + 1 >= args.Length)
        {
            throw new ArgumentException($"Missing value after {flag}.");
        }

        index++;
        return args[index];
    }

    private static List<(int Year, int Month)> ExpandMonths(string startYm, string endYm)
    {
        DateOnly start = DateOnly.ParseExact(startYm + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        DateOnly end = DateOnly.ParseExact(endYm + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (end < start)
        {
            throw new ArgumentException($"End month {endYm} precedes start month {startYm}.");
        }

        List<(int Year, int Month)> result = [];
        for (DateOnly cur = start; cur <= end; cur = cur.AddMonths(1))
        {
            result.Add((cur.Year, cur.Month));
        }

        return result;
    }

    private static List<DownloadItem> BuildDownloadList(List<(int Year, int Month)> months)
    {
        List<DownloadItem> list = [];
        foreach (AssetSpec asset in Assets)
        {
            foreach ((int year, int month) in months)
            {
                string ym = string.Create(CultureInfo.InvariantCulture, $"{year:0000}-{month:00}");
                string perpRel = $"futures/um/monthly/klines/{asset.RawSymbol}/1h/{asset.RawSymbol}-1h-{ym}.zip";
                string fundRel = $"futures/um/monthly/fundingRate/{asset.RawSymbol}/{asset.RawSymbol}-fundingRate-{ym}.zip";
                string spotRel = $"spot/monthly/klines/{asset.RawSymbol}/1h/{asset.RawSymbol}-1h-{ym}.zip";

                list.Add(new DownloadItem(asset.RawSymbol, FeedKind.PerpKline, ym, perpRel));
                list.Add(new DownloadItem(asset.RawSymbol, FeedKind.Funding, ym, fundRel));
                list.Add(new DownloadItem(asset.RawSymbol, FeedKind.SpotKline, ym, spotRel));
            }
        }

        return list;
    }

    private static async Task<Dictionary<string, string>> DownloadAndVerifyAllAsync(
        HttpClient http,
        List<DownloadItem> items,
        string cacheDir,
        Dictionary<string, string>? expectedManifest)
    {
        Dictionary<string, string> hashes = new(StringComparer.Ordinal);
        using SemaphoreSlim gate = new(6);
        object sync = new();
        int completed = 0;

        Task[] tasks = items.Select(async item =>
        {
            await gate.WaitAsync().ConfigureAwait(false);
            try
            {
                string localPath = Path.Combine(cacheDir, item.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                string checksumPath = localPath + ".CHECKSUM";
                Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);

                if (!File.Exists(localPath))
                {
                    await DownloadWithRetryAsync(http, $"{BinanceVisionBase}/{item.RelativePath}", localPath).ConfigureAwait(false);
                }

                if (!File.Exists(checksumPath))
                {
                    await DownloadWithRetryAsync(http, $"{BinanceVisionBase}/{item.RelativePath}.CHECKSUM", checksumPath).ConfigureAwait(false);
                }

                string actualHash = ComputeSha256Hex(localPath);
                string officialChecksumLine = await File.ReadAllTextAsync(checksumPath).ConfigureAwait(false);
                string officialHash = officialChecksumLine.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0].ToLowerInvariant();

                if (!string.Equals(actualHash, officialHash, StringComparison.Ordinal))
                {
                    File.Delete(localPath);
                    throw new InvalidDataException($"Binance official SHA-256 mismatch for {item.RelativePath}: expected {officialHash}, got {actualHash}.");
                }

                if (expectedManifest is not null)
                {
                    if (!expectedManifest.TryGetValue(item.RelativePath, out string? pinnedHash))
                    {
                        throw new InvalidDataException($"Manifest does not contain entry for {item.RelativePath}.");
                    }

                    if (!string.Equals(actualHash, pinnedHash, StringComparison.Ordinal))
                    {
                        throw new InvalidDataException($"Pinned manifest SHA-256 mismatch for {item.RelativePath}: expected {pinnedHash}, got {actualHash}.");
                    }
                }

                lock (sync)
                {
                    hashes[item.RelativePath] = actualHash;
                    completed++;
                    if (completed % 60 == 0 || completed == items.Count)
                    {
                        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  Verified {completed}/{items.Count} archives..."));
                    }
                }
            }
            finally
            {
                gate.Release();
            }
        }).ToArray();

        await Task.WhenAll(tasks).ConfigureAwait(false);
        return hashes;
    }

    private static async Task DownloadWithRetryAsync(HttpClient http, string url, string destination)
    {
        string temp = destination + ".tmp";
        for (int attempt = 1; attempt <= 4; attempt++)
        {
            try
            {
                using HttpResponseMessage response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await using (FileStream fs = File.Create(temp))
                {
                    await response.Content.CopyToAsync(fs).ConfigureAwait(false);
                }

                File.Move(temp, destination, overwrite: true);
                return;
            }
            catch (Exception) when (attempt < 4)
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(500 * attempt)).ConfigureAwait(false);
            }
        }
    }

    private static string ComputeSha256Hex(string filePath)
    {
        using FileStream stream = File.OpenRead(filePath);
        byte[] hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static Dictionary<string, string> LoadManifest(string path)
    {
        Dictionary<string, string> map = new(StringComparer.Ordinal);
        foreach (string rawLine in File.ReadAllLines(path))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            string[] parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                throw new FormatException($"Malformed manifest line: {rawLine}");
            }

            map[parts[1]] = parts[0].ToLowerInvariant();
        }

        return map;
    }

    private static void WriteManifest(string path, Dictionary<string, string> hashes)
    {
        List<string> lines = hashes
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"{kv.Value}  {kv.Key}")
            .ToList();
        File.WriteAllText(path, string.Join('\n', lines) + "\n");
    }

    private static List<Instrument> BuildInstruments()
    {
        UnixNanos genesis = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero));
        List<Instrument> list = [];

        foreach (AssetSpec a in Assets)
        {
            list.Add(new CryptoPerpetual(new InstrumentSpec
            {
                Id = new MarketKey(new Symbol(a.RawSymbol + "-PERP"), Binance),
                RawSymbol = new Symbol(a.RawSymbol),
                AssetClass = AssetClass.Crypto,
                InstrumentClass = InstrumentClass.Swap,
                BaseCurrency = a.BaseCurrency,
                QuoteCurrency = Currencies.USDT,
                SettlementCurrency = Currencies.USDT,
                IsInverse = false,
                PricePrecision = a.PricePrecision,
                SizePrecision = a.SizePrecision,
                PriceIncrement = new Price(a.PriceIncrement, a.PricePrecision),
                SizeIncrement = new Quantity(a.SizeIncrement, a.SizePrecision),
                MinQuantity = new Quantity(a.MinQty, a.SizePrecision),
                MinNotional = new Money(a.MinNotional, Currencies.USDT),
                MakerFee = 0.0002m,
                TakerFee = 0.0005m,
                MarginInit = 0.05m,
                MarginMaint = 0.025m,
                MarginSource = MarginSource.VenueWideDefault,
                EventTime = genesis,
                CreatedTime = genesis,
            }));

            list.Add(new CurrencyPair(new InstrumentSpec
            {
                Id = new MarketKey(new Symbol(a.RawSymbol), Binance),
                RawSymbol = new Symbol(a.RawSymbol),
                AssetClass = AssetClass.Crypto,
                InstrumentClass = InstrumentClass.Spot,
                BaseCurrency = a.BaseCurrency,
                QuoteCurrency = Currencies.USDT,
                SettlementCurrency = Currencies.USDT,
                IsInverse = false,
                PricePrecision = a.PricePrecision,
                SizePrecision = a.SizePrecision,
                PriceIncrement = new Price(a.PriceIncrement, a.PricePrecision),
                SizeIncrement = new Quantity(a.SizeIncrement, a.SizePrecision),
                MinQuantity = new Quantity(a.MinQty, a.SizePrecision),
                MinNotional = new Money(a.MinNotional, Currencies.USDT),
                MakerFee = 0.001m,
                TakerFee = 0.001m,
                MarginInit = 0m,
                MarginMaint = 0m,
                MarginSource = MarginSource.NotMargined,
                EventTime = genesis,
                CreatedTime = genesis,
            }));
        }

        return list;
    }

    private static List<Bar> ParseBars(IEnumerable<DownloadItem> files, string cacheDir, Instrument instrument, CandleSeries series)
    {
        SortedDictionary<long, Bar> byCloseMs = new();
        foreach (DownloadItem item in files.OrderBy(x => x.YearMonth, StringComparer.Ordinal))
        {
            string zipPath = Path.Combine(cacheDir, item.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            using ZipArchive archive = ZipFile.OpenRead(zipPath);
            ZipArchiveEntry entry = archive.Entries[0];
            using StreamReader reader = new(entry.Open());
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (line.Length == 0 || !char.IsAsciiDigit(line[0]))
                {
                    continue;
                }

                string[] cols = line.Split(',');
                if (cols.Length < 6)
                {
                    continue;
                }

                long rawOpen = long.Parse(cols[0], CultureInfo.InvariantCulture);
                long openMs = rawOpen >= MicrosecondThreshold ? rawOpen / 1_000L : rawOpen;
                // Stamp at canonical 1h close time (HH:59:59.999 UTC) so bar close precedes the next 8h funding mark (HH:00:00.000 UTC).
                long closeMs = openMs + HourMillis - 1L;
                UnixNanos ts = UnixNanos.FromMilliseconds(closeMs);

                Price open = instrument.MakePrice(decimal.Parse(cols[1], NumberStyles.Float, CultureInfo.InvariantCulture));
                Price high = instrument.MakePrice(decimal.Parse(cols[2], NumberStyles.Float, CultureInfo.InvariantCulture));
                Price low = instrument.MakePrice(decimal.Parse(cols[3], NumberStyles.Float, CultureInfo.InvariantCulture));
                Price close = instrument.MakePrice(decimal.Parse(cols[4], NumberStyles.Float, CultureInfo.InvariantCulture));
                Quantity volume = instrument.MakeQuantity(decimal.Parse(cols[5], NumberStyles.Float, CultureInfo.InvariantCulture));

                if (high.Value < low.Value)
                {
                    continue;
                }

                byCloseMs[closeMs] = new Bar(series, open, high, low, close, volume, ts, ts);
            }
        }

        return [.. byCloseMs.Values];
    }

    private static List<FundingRateUpdate> ParseFunding(IEnumerable<DownloadItem> files, string cacheDir, MarketKey perpKey)
    {
        SortedDictionary<long, FundingRateUpdate> byCalcMs = new();
        foreach (DownloadItem item in files.OrderBy(x => x.YearMonth, StringComparer.Ordinal))
        {
            string zipPath = Path.Combine(cacheDir, item.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            using ZipArchive archive = ZipFile.OpenRead(zipPath);
            ZipArchiveEntry entry = archive.Entries[0];
            using StreamReader reader = new(entry.Open());
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (line.Length == 0 || !char.IsAsciiDigit(line[0]))
                {
                    continue;
                }

                string[] cols = line.Split(',');
                if (cols.Length < 3)
                {
                    continue;
                }

                long calcMs = long.Parse(cols[0], CultureInfo.InvariantCulture);
                int intervalHours = int.Parse(cols[1], CultureInfo.InvariantCulture);
                decimal rate = decimal.Parse(cols[2], NumberStyles.Float, CultureInfo.InvariantCulture);

                UnixNanos ts = UnixNanos.FromMilliseconds(calcMs);
                UnixNanos nextTs = UnixNanos.FromMilliseconds(calcMs + intervalHours * HourMillis);
                byCalcMs[calcMs] = new FundingRateUpdate(perpKey, rate, nextTs, ts, ts);
            }
        }

        return [.. byCalcMs.Values];
    }

    private enum FeedKind
    {
        PerpKline,
        SpotKline,
        Funding,
    }

    private sealed record AssetSpec(
        string RawSymbol,
        Currency BaseCurrency,
        byte PricePrecision,
        decimal PriceIncrement,
        byte SizePrecision,
        decimal SizeIncrement,
        decimal MinQty,
        decimal MinNotional);

    private sealed record DownloadItem(string Asset, FeedKind Kind, string YearMonth, string RelativePath);
}
