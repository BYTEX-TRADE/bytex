using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

string outputDir = Path.GetFullPath("./carry-funding-data");
string checksumPath = Path.GetFullPath("./examples/community/faiz-abdurrachman-carry-funding-nodes/checksums.sha256");
bool offline = false;
bool writeChecksums = false;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--output" when i + 1 < args.Length: outputDir = Path.GetFullPath(args[++i]); break;
        case "--checksums" when i + 1 < args.Length: checksumPath = Path.GetFullPath(args[++i]); break;
        case "--offline": offline = true; break;
        case "--write-checksums": writeChecksums = true; break;
    }
}

string[] months =
[
    "2024-07", "2024-08", "2024-09", "2024-10", "2024-11", "2024-12",
    "2025-01", "2025-02", "2025-03", "2025-04", "2025-05", "2025-06",
    "2025-07", "2025-08", "2025-09", "2025-10", "2025-11", "2025-12",
    "2026-01", "2026-02", "2026-03", "2026-04", "2026-05", "2026-06",
];

const string baseUrl = "https://data.binance.vision/data/futures/um/monthly";
var files = months
    .SelectMany(ym => new[]
    {
        (Name: $"BTCUSDT-1h-{ym}.zip", Url: $"{baseUrl}/klines/BTCUSDT/1h/BTCUSDT-1h-{ym}.zip", IsFunding: false),
        (Name: $"BTCUSDT-fundingRate-{ym}.zip", Url: $"{baseUrl}/fundingRate/BTCUSDT/BTCUSDT-fundingRate-{ym}.zip", IsFunding: true),
    })
    .OrderBy(f => f.Name, StringComparer.Ordinal)
    .ToArray();

string rawDir = Path.Combine(outputDir, "raw");
Directory.CreateDirectory(rawDir);

Dictionary<string, string> expectedHashes = new(StringComparer.Ordinal);
if (!writeChecksums)
{
    if (!File.Exists(checksumPath))
    {
        throw new FileNotFoundException($"Expected pinned checksums file at '{checksumPath}'.", checksumPath);
    }

    foreach (string line in await File.ReadAllLinesAsync(checksumPath))
    {
        string trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed.StartsWith('#'))
        {
            continue;
        }

        string[] parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            throw new InvalidDataException($"Malformed checksum line: '{trimmed}'.");
        }

        expectedHashes[parts[1]] = parts[0].ToLowerInvariant();
    }
}

using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(45) };
using SemaphoreSlim gate = new(4);
Dictionary<string, string> actualHashes = new(StringComparer.Ordinal);
object hashLock = new();

await Task.WhenAll(files.Select(async file =>
{
    string dest = Path.Combine(rawDir, file.Name);
    if (!File.Exists(dest))
    {
        if (offline)
        {
            throw new FileNotFoundException($"Offline mode: missing cached archive '{dest}'.", dest);
        }

        await gate.WaitAsync();
        try
        {
            byte[] bytes = await DownloadWithRetryAsync(http, file.Url);
            string tmp = dest + ".tmp";
            await File.WriteAllBytesAsync(tmp, bytes);
            File.Move(tmp, dest, overwrite: true);
        }
        finally
        {
            gate.Release();
        }
    }

    string sha = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(dest)));
    if (!writeChecksums)
    {
        if (!expectedHashes.TryGetValue(file.Name, out string? want) || !string.Equals(sha, want, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"SHA-256 mismatch for '{file.Name}': expected {want ?? "<missing>"}, got {sha}.");
        }
    }

    lock (hashLock)
    {
        actualHashes[file.Name] = sha;
    }
}));

if (writeChecksums)
{
    Directory.CreateDirectory(Path.GetDirectoryName(checksumPath)!);
    await File.WriteAllLinesAsync(checksumPath, files.Select(f => $"{actualHashes[f.Name]}  {f.Name}"));
    Console.WriteLine($"Wrote {files.Length} SHA-256 checksums to {checksumPath}");
}

MarketKey marketKey = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP");
CandleSeries series = new(marketKey, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last), CandleOrigin.Provider);
CryptoPerpetual perp = new(new InstrumentSpec
{
    Id = marketKey,
    RawSymbol = new Symbol("BTCUSDT"),
    AssetClass = AssetClass.Crypto,
    InstrumentClass = InstrumentClass.Swap,
    QuoteCurrency = Currencies.USDT,
    BaseCurrency = Currencies.BTC,
    SettlementCurrency = Currencies.USDT,
    PricePrecision = 2,
    SizePrecision = 3,
    PriceIncrement = new Price(0.10m, 2),
    SizeIncrement = new Quantity(0.001m, 3),
    MinQuantity = new Quantity(0.001m, 3),
    MarginInit = 0.05m,
    MarginMaint = 0.005m,
    MaxLeverage = 20m,
    MakerFee = 0.0002m,
    TakerFee = 0.0005m,
});

SortedDictionary<long, Bar> bars = new();
SortedDictionary<long, FundingRateUpdate> funding = new();
int snappedCount = 0;

foreach (var file in files)
{
    using ZipArchive zip = ZipFile.OpenRead(Path.Combine(rawDir, file.Name));
    ZipArchiveEntry entry = zip.Entries.First(e => e.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase));
    using StreamReader reader = new(entry.Open());
    string? line;
    while ((line = await reader.ReadLineAsync()) is not null)
    {
        if (string.IsNullOrWhiteSpace(line) || !char.IsDigit(line[0]))
        {
            continue;
        }

        string[] cols = line.Split(',');
        if (!file.IsFunding)
        {
            long openMs = ToMillis(long.Parse(cols[0], CultureInfo.InvariantCulture));
            long closeMs = openMs + 3_600_000L;
            UnixNanos ts = UnixNanos.FromMilliseconds(closeMs);
            bars[closeMs] = new Bar(
                series,
                new Price(Dec(cols[1]), 2),
                new Price(Dec(cols[2]), 2),
                new Price(Dec(cols[3]), 2),
                new Price(Dec(cols[4]), 2),
                new Quantity(Dec(cols[5]), 3),
                ts,
                ts);
        }
        else
        {
            long rawMs = ToMillis(long.Parse(cols[0], CultureInfo.InvariantCulture));
            long snappedMs = ((rawMs + 60_000L) / 3_600_000L) * 3_600_000L;
            long calcMs = Math.Abs(rawMs - snappedMs) <= 60_000L ? snappedMs : rawMs;
            if (calcMs != rawMs)
            {
                snappedCount++;
            }

            int intervalHours = int.Parse(cols[1], CultureInfo.InvariantCulture);
            decimal rate = Dec(cols[2]);
            UnixNanos ts = UnixNanos.FromMilliseconds(calcMs);
            UnixNanos next = UnixNanos.FromMilliseconds(calcMs + intervalHours * 3_600_000L);
            funding[calcMs] = new FundingRateUpdate(marketKey, rate, next, ts, ts);
        }
    }
}

foreach (string sub in new[] { "bars", "funding", "instruments", ".journal", "snapshots" })
{
    string path = Path.Combine(outputDir, sub);
    if (Directory.Exists(path))
    {
        Directory.Delete(path, recursive: true);
    }
}

MarketArchive archive = new(outputDir);
await archive.WriteInstrumentsAsync([perp]);
await archive.WriteBarsAsync(bars.Values);
await archive.WriteFundingRatesAsync(funding.Values);

IReadOnlyList<CatalogProblem> problems = archive.Check();
if (problems.Count > 0)
{
    throw new InvalidOperationException($"Catalog integrity check failed: {string.Join("; ", problems)}");
}

Console.WriteLine($"Catalog ready at {outputDir}: {bars.Count} 1h bars, {funding.Count} funding prints ({snappedCount} calc_time ms-drift snapped to UTC hour), 0 catalog problems.");

static long ToMillis(long raw) => raw >= 100_000_000_000_000L ? raw / 1_000L : raw;
static decimal Dec(string s) => decimal.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

static async Task<byte[]> DownloadWithRetryAsync(HttpClient http, string url)
{
    Exception? last = null;
    for (int attempt = 1; attempt <= 3; attempt++)
    {
        try
        {
            return await http.GetByteArrayAsync(url);
        }
        catch (Exception ex) when (attempt < 3)
        {
            last = ex;
            await Task.Delay(TimeSpan.FromMilliseconds(400 * attempt));
        }
    }

    throw new HttpRequestException($"Failed to download {url} after 3 attempts.", last);
}
