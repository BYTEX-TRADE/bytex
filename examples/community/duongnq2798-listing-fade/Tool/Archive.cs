using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using Bytex.Core.Model.Primitives;

namespace ListingFade.Tool;

/// <summary>An hourly candle exactly as published, stamped with the time it closed.</summary>
public readonly record struct Candle(UnixNanos Close, decimal Open, decimal High, decimal Low, decimal Last, decimal Volume);

/// <summary>Downloads monthly files of the Binance USD-M archive into a local cache and reads them.</summary>
public sealed class Archive(string cacheDirectory)
{
    private const string BaseUrl = "https://data.binance.vision/data/futures/um/monthly/";
    private const int Connections = 6;
    private const int Attempts = 6;

    /// <summary>Fetches what the cache lacks. Returns the number of requests that brought a file.</summary>
    public async Task<int> FetchAsync(IReadOnlyCollection<string> files)
    {
        Directory.CreateDirectory(cacheDirectory);
        List<string> missing = files.Distinct(StringComparer.Ordinal).Where(f => !File.Exists(PathOf(f))).ToList();
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };
        int done = 0;
        await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = Connections }, async (file, ct) =>
        {
            byte[] bytes = await DownloadAsync(http, BaseUrl + file, ct);
            string path = PathOf(file);
            await File.WriteAllBytesAsync(path + ".part", bytes, ct);
            File.Move(path + ".part", path, overwrite: true);
            if (Interlocked.Increment(ref done) is int n && n % 200 == 0)
            {
                Console.WriteLine($"  {n} of {missing.Count} files");
            }
        });
        return missing.Count;
    }

    /// <summary>Compares the pinned digest of a window with its cached files; removes them when it differs.</summary>
    public void Check(Window window)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string file in window.Files)
        {
            hash.AppendData(File.ReadAllBytes(PathOf(file)));
        }

        string actual = Convert.ToHexStringLower(hash.GetHashAndReset());
        if (actual == window.Sha256)
        {
            return;
        }

        foreach (string file in window.Files)
        {
            File.Delete(PathOf(file));
        }

        throw new InvalidDataException($"SHA-256 of the {window.Contract} files for {window.Symbol} is {actual}, pinned {window.Sha256}. The files were removed; run prepare again, and if it repeats the archive has been revised.");
    }

    public IReadOnlyList<Candle> Candles(Window window) => window.CandleFiles.SelectMany(Rows).Select(f => new Candle(
        UnixNanos.FromMilliseconds(Whole(f[0])) + ListingFadeRules.BarLength, Number(f[1]), Number(f[2]), Number(f[3]), Number(f[4]), Number(f[5]))).ToList();

    /// <summary>Settlements as published, with the stamp's few milliseconds of jitter rounded away to the hour.</summary>
    public IReadOnlyList<(UnixNanos Time, decimal Rate)> Funding(Window window) => window.FundingFiles.SelectMany(Rows).Select(f =>
        (UnixNanos.FromMilliseconds(Whole(f[0])).AddNanos(UnixNanos.NanosPerHour / 2).FloorTo(UnixNanos.NanosPerHour), Number(f[2]))).ToList();

    internal static async Task<byte[]> DownloadAsync(HttpClient http, string url, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await http.GetByteArrayAsync(url, ct);
            }
            catch (Exception e) when (attempt < Attempts && e is HttpRequestException or TaskCanceledException)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt)), ct);
            }
        }
    }

    private static long Whole(string text) => long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

    private static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>Data rows of the one CSV inside a zip. Older months have no header line.</summary>
    private IEnumerable<string[]> Rows(string file)
    {
        using ZipArchive zip = ZipFile.OpenRead(PathOf(file));
        using StreamReader reader = new(zip.Entries.Single().Open());
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0 && char.IsAsciiDigit(line[0]))
            {
                yield return line.Split(',');
            }
        }
    }

    private string PathOf(string file) => Path.Combine(cacheDirectory, Path.GetFileName(file));
}
