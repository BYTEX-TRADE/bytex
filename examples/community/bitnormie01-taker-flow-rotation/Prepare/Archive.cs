using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace TakerFlowRotation.Prepare;

/// <summary>One line of the manifest: every archive file of one kind for one coin, and a hash over all of them.</summary>
internal sealed record ManifestLine(string Kind, string Symbol, IReadOnlyList<string> Periods, string Sha256)
{
    public IEnumerable<string> Paths => Periods.Select(period =>
    {
        string cadence = period.Length == 7 ? "monthly" : "daily";
        return Kind == "funding"
            ? $"data/futures/um/{cadence}/fundingRate/{Symbol}/{Symbol}-fundingRate-{period}.zip"
            : $"data/futures/um/{cadence}/klines/{Symbol}/{Kind}/{Symbol}-{Kind}-{period}.zip";
    });

    public static IReadOnlyList<ManifestLine> Read(string path) =>
        [.. File.ReadLines(path).Skip(1).Where(l => l.Length > 0).Select(l =>
        {
            string[] cells = l.Split(',');
            return new ManifestLine(cells[0], cells[1], [.. cells[2].Split(' ').SelectMany(Expand)], cells[3]);
        })];

    /// <summary>"2020-01..2020-03" is three months; anything else is itself.</summary>
    private static IEnumerable<string> Expand(string period)
    {
        string[] ends = period.Split("..");
        if (ends.Length == 1)
        {
            yield return period;
            yield break;
        }

        DateTime last = DateTime.ParseExact(ends[1], "yyyy-MM", CultureInfo.InvariantCulture);
        for (DateTime month = DateTime.ParseExact(ends[0], "yyyy-MM", CultureInfo.InvariantCulture); month <= last; month = month.AddMonths(1))
        {
            yield return month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        }
    }
}

/// <summary>Binance's public archive, kept on disk so that a second run downloads nothing.</summary>
internal sealed class Archive(string root) : IDisposable
{
    private const string Address = "https://data.binance.vision/";
    private const int Attempts = 6;
    private readonly HttpClient _http = new(new SocketsHttpHandler { MaxConnectionsPerServer = 32 }) { Timeout = TimeSpan.FromMinutes(2) };

    public async Task DownloadAsync(IReadOnlyList<string> paths)
    {
        List<string> missing = [.. paths.Where(p => !File.Exists(Local(p)))];
        Console.WriteLine(Text($"{paths.Count} archive files, {missing.Count} to download"));
        int done = 0;
        await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = 32 }, async (path, ct) =>
        {
            byte[] content = await FetchAsync(path, ct).ConfigureAwait(false);
            Directory.CreateDirectory(Path.GetDirectoryName(Local(path))!);
            string partial = Local(path) + ".part";
            await File.WriteAllBytesAsync(partial, content, ct).ConfigureAwait(false);
            File.Move(partial, Local(path), overwrite: true);
            if (Interlocked.Increment(ref done) % 2000 == 0)
            {
                Console.WriteLine(Text($"  {done} of {missing.Count}"));
            }
        }).ConfigureAwait(false);
    }

    private async Task<byte[]> FetchAsync(string path, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await _http.GetByteArrayAsync(new Uri(Address + path), ct).ConfigureAwait(false);
            }
            catch (Exception e) when (attempt < Attempts && e is HttpRequestException { StatusCode: not System.Net.HttpStatusCode.NotFound } or TaskCanceledException or IOException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(250 << attempt), ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The hash of a manifest line: over the hashes of its files, in order.</summary>
    public string Hash(ManifestLine line)
    {
        StringBuilder all = new();
        foreach (string path in line.Paths)
        {
            all.Append(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Local(path)))));
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(all.ToString())));
    }

    /// <summary>The rows of one zipped CSV, without its header where it has one.</summary>
    public IEnumerable<string[]> Rows(string path)
    {
        using ZipArchive zip = ZipFile.OpenRead(Local(path));
        using StreamReader reader = new(zip.Entries.Single().Open());
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0 && char.IsAsciiDigit(line[0]))
            {
                yield return line.Split(',');
            }
        }
    }

    private string Local(string path) => Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));

    internal static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    public void Dispose() => _http.Dispose();
}
