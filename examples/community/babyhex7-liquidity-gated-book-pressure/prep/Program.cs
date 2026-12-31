using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using Babyhex7.BookPressure.Prep;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

// Builds a backtest catalog from the free Tardis book_snapshot_25 files (the first day of every month needs no key).
//
//   dotnet run -c Release --project <this>/prep -- \
//     --instrument <json> --raw <dir> --catalog <dir> --manifest <file> --dates 2024-01-01,2024-02-01 [--write-manifest]
//     [--exchange binance-futures --funding <dir>]
//
// With --funding, the settled funding rates of each day are read from Binance's monthly file
// (data.binance.vision, futures/um/monthly/fundingRate) and written beside the book, so a perpetual run is charged
// funding on any position held across a settlement.
//
// Every downloaded file is checked against the SHA-256 manifest. With --write-manifest, a file missing from the
// manifest is added instead of refused (used once, by the author, to create the manifest).
Dictionary<string, string> options = ParseArgs(args);
string instrumentPath = Required(options, "instrument");
string rawDir = Required(options, "raw");
string catalogDir = Required(options, "catalog");
string manifestPath = Required(options, "manifest");
string exchange = options.GetValueOrDefault("exchange", "binance");
TimeSpan interval = TimeSpan.FromMilliseconds(int.Parse(options.GetValueOrDefault("interval-ms", "1000"), CultureInfo.InvariantCulture));
bool writeManifest = options.ContainsKey("write-manifest");
string? fundingDir = options.GetValueOrDefault("funding");
string[] dates = Required(options, "dates").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

Instrument instrument = InstrumentJson.Deserialize(await File.ReadAllTextAsync(instrumentPath));
string symbol = instrument.RawSymbol.Value;
Directory.CreateDirectory(rawDir);
SortedDictionary<string, string> manifest = ReadManifest(manifestPath);

MarketArchive archive = new(catalogDir);
await archive.WriteInstrumentsAsync([instrument]);

using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(10) };
foreach (string date in dates)
{
    DateOnly day = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    if (day.Day != 1)
    {
        throw new ArgumentException($"{date}: only the first day of a month is free on Tardis.");
    }

    string name = $"{exchange}_book_snapshot_25_{day:yyyy-MM-dd}_{symbol}.csv.gz";
    string file = Path.Combine(rawDir, name);
    if (!File.Exists(file))
    {
        string url = $"https://datasets.tardis.dev/v1/{exchange}/book_snapshot_25/{day:yyyy}/{day:MM}/{day:dd}/{symbol}.csv.gz";
        Console.WriteLine($"download {url}");
        byte[] bytes = await DownloadAsync(http, new Uri(url));
        await File.WriteAllBytesAsync(file + ".part", bytes);
        File.Move(file + ".part", file, overwrite: true);
    }

    string hash = await VerifyAsync(file, name);

    SnapshotSampler sampler = new(instrument.Id, interval, instrument.PricePrecision, instrument.SizePrecision);
    List<OrderBookDepth> day1 = [];
    await using (FileStream stream = File.OpenRead(file))
    await using (GZipStream gzip = new(stream, CompressionMode.Decompress))
    using (StreamReader reader = new(gzip))
    {
        _ = await reader.ReadLineAsync(); // header
        string? line;
        while ((line = await reader.ReadLineAsync()) is not null)
        {
            if (sampler.Add(line.Split(',')) is { } snapshot)
            {
                day1.Add(snapshot);
            }
        }
    }

    if (sampler.Flush() is { } tail)
    {
        day1.Add(tail);
    }

    await archive.WriteOrderBookDepthAsync(day1);
    Console.WriteLine($"{date}: {sampler.RowsRead} rows -> {day1.Count} snapshots, sha256 {hash}");

    if (fundingDir is not null)
    {
        Directory.CreateDirectory(fundingDir);
        string zipName = $"{symbol}-fundingRate-{day:yyyy-MM}.zip";
        string zipFile = Path.Combine(fundingDir, zipName);
        if (!File.Exists(zipFile))
        {
            string url = $"https://data.binance.vision/data/futures/um/monthly/fundingRate/{symbol}/{zipName}";
            Console.WriteLine($"download {url}");
            await File.WriteAllBytesAsync(zipFile, await DownloadAsync(http, new Uri(url)));
        }

        _ = await VerifyAsync(zipFile, zipName);
        long from = new DateTimeOffset(day.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeMilliseconds();
        long to = from + (long)TimeSpan.FromDays(1).TotalMilliseconds;
        List<FundingRateUpdate> rates = [];
        using (ZipArchive zip = ZipFile.OpenRead(zipFile))
        using (StreamReader reader = new(zip.Entries.Single().Open()))
        {
            _ = await reader.ReadLineAsync(); // calc_time,funding_interval_hours,last_funding_rate
            string? line;
            while ((line = await reader.ReadLineAsync()) is not null)
            {
                string[] f = line.Split(',');
                long ms = long.Parse(f[0], CultureInfo.InvariantCulture);
                if (ms < from || ms >= to)
                {
                    continue;
                }

                UnixNanos at = new(ms * 1_000_000L);
                UnixNanos next = new((ms + long.Parse(f[1], CultureInfo.InvariantCulture) * 3_600_000L) * 1_000_000L);
                rates.Add(new FundingRateUpdate(instrument.Id, decimal.Parse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture), next, at, at));
            }
        }

        await archive.WriteFundingRatesAsync(rates);
        Console.WriteLine($"{date}: {rates.Count} funding settlements ({string.Join(", ", rates.Select(r => r.Rate.ToString(CultureInfo.InvariantCulture)))})");
    }
}

if (writeManifest)
{
    await File.WriteAllLinesAsync(manifestPath, manifest.Select(kv => $"{kv.Value}  {kv.Key}"));
}

return 0;

async Task<string> VerifyAsync(string file, string name)
{
    string hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(File.OpenRead(file)));
    if (manifest.TryGetValue(name, out string? expected))
    {
        if (!string.Equals(expected, hash, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{name}: SHA-256 {hash} does not match the manifest ({expected}).");
        }
    }
    else if (writeManifest)
    {
        manifest[name] = hash;
    }
    else
    {
        throw new InvalidDataException($"{name} is not in the manifest {manifestPath}.");
    }

    return hash;
}

static Dictionary<string, string> ParseArgs(string[] args)
{
    Dictionary<string, string> result = new(StringComparer.Ordinal);
    for (int i = 0; i < args.Length; i++)
    {
        if (!args[i].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Unexpected argument {args[i]}");
        }

        string key = args[i][2..];
        result[key] = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : "true";
    }

    return result;
}

static async Task<byte[]> DownloadAsync(HttpClient http, Uri url)
{
    // The vendor redirects to object storage; a failed name lookup or a dropped transfer is retried a few times.
    for (int attempt = 1; ; attempt++)
    {
        try
        {
            return await http.GetByteArrayAsync(url);
        }
        catch (HttpRequestException e) when (attempt < 4)
        {
            Console.WriteLine($"attempt {attempt} failed ({e.Message}); retrying");
            await Task.Delay(TimeSpan.FromSeconds(5 * attempt));
        }
    }
}

static string Required(Dictionary<string, string> options, string key) =>
    options.TryGetValue(key, out string? value) ? value : throw new ArgumentException($"--{key} is required");

static SortedDictionary<string, string> ReadManifest(string path)
{
    SortedDictionary<string, string> result = new(StringComparer.Ordinal);
    if (!File.Exists(path))
    {
        return result;
    }

    foreach (string line in File.ReadAllLines(path))
    {
        string[] parts = line.Split("  ", 2, StringSplitOptions.TrimEntries);
        if (parts.Length == 2)
        {
            result[parts[1]] = parts[0];
        }
    }

    return result;
}
