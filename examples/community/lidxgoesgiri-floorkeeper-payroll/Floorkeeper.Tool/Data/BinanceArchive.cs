using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Floorkeeper.Strategies.Floor;

namespace Floorkeeper.Tool.Data;

/// <summary>A file of the public archive whose content matched its checksum.</summary>
internal sealed record ArchiveFile(string Path, byte[] Content);

/// <summary>
/// The price files Binance publishes at data.binance.vision. No file leaves this class without having matched its SHA-256.
/// </summary>
internal sealed class BinanceArchive : IDisposable
{
    private const int _downloadsAtOnce = 6;
    private const int _largestFile = 20 * 1024 * 1024;

    /// <summary>Spot files count in microseconds since 2025. A time in milliseconds stays below this until the year 5138.</summary>
    private const long _firstMicroseconds = 100_000_000_000_000;

    private static readonly int[] _pauses = [1, 3, 9];

    private readonly HttpClient _http;
    private readonly string _folder;
    private readonly TimeSpan _pause;

    public BinanceArchive(HttpMessageHandler http, string folder, TimeSpan pause)
    {
        _http = new HttpClient(http, disposeHandler: false)
        {
            BaseAddress = new Uri("https://data.binance.vision/data/"),
            Timeout = TimeSpan.FromSeconds(30),
            MaxResponseContentBufferSize = _largestFile,
        };
        _folder = folder;
        _pause = pause;
    }

    public void Dispose() => _http.Dispose();

    /// <summary>The files in the order asked for. A copy on disk that matches its checksum is not downloaded again.</summary>
    public Task<ArchiveFile[]> FetchAsync(IReadOnlyList<(string Path, string Sha256)> files) =>
        SeveralAtOnceAsync(files, (file, ct) => FetchAsync(file.Path, file.Sha256, ct));

    /// <summary>The checksum Binance publishes next to each file, or null where there is no such file.</summary>
    public Task<string?[]> PublishedChecksumsAsync(IReadOnlyList<string> paths) =>
        SeveralAtOnceAsync(paths, async (path, ct) =>
            await DownloadAsync($"{path}.CHECKSUM", ct) is { } text ? Encoding.ASCII.GetString(text).Split(' ')[0] : null);

    /// <summary>Hourly bars. A bar is stamped with the time it closes, as the Engine's own Binance adapter does.</summary>
    public static IEnumerable<Bar> ReadBars(ArchiveFile file, CandleSeries series, InstrumentRow terms)
    {
        foreach (string[] row in ReadRows(file, columns: 6))
        {
            UnixNanos close = Time(file, row[0]).AddNanos(UnixNanos.NanosPerHour);
            Price[] prices = [.. row[1..5].Select(text => ExactPrice(file, text, terms))];
            // Volume only limits how much of an order fills in one bar, so it may lose the digits an order cannot have.
            decimal volume = FloorRule.RoundDown(Number(file, row[5]), terms.SizeStep);
            yield return new Bar(series, prices[0], prices[1], prices[2], prices[3], new Quantity(volume, terms.SizeStep.Scale), close, close);
        }
    }

    public static IEnumerable<FundingRateUpdate> ReadFunding(ArchiveFile file, MarketKey market)
    {
        foreach (string[] row in ReadRows(file, columns: 3))
        {
            UnixNanos time = Time(file, row[0]);
            UnixNanos next = time.AddNanos((long)Number(file, row[1]) * UnixNanos.NanosPerHour);
            yield return new FundingRateUpdate(market, Number(file, row[2]), next, time, time);
        }
    }

    public static int CountRows(ArchiveFile file) => ReadRows(file, columns: 1).Count();

    private static async Task<TResult[]> SeveralAtOnceAsync<T, TResult>(IReadOnlyList<T> items, Func<T, CancellationToken, Task<TResult>> work)
    {
        TResult[] results = new TResult[items.Count];
        ParallelOptions options = new() { MaxDegreeOfParallelism = _downloadsAtOnce };
        await Parallel.ForEachAsync(Enumerable.Range(0, items.Count), options, async (i, ct) => results[i] = await work(items[i], ct));
        return results;
    }

    private async Task<ArchiveFile> FetchAsync(string path, string sha256, CancellationToken ct)
    {
        string local = Path.Combine(_folder, path);
        if (File.Exists(local))
        {
            byte[] kept = await File.ReadAllBytesAsync(local, ct);
            if (Sha256(kept) == sha256)
            {
                return new ArchiveFile(path, kept);
            }
        }

        byte[] content = await DownloadAsync(path, ct) ?? throw new CheckFailedException($"{path} is not published.");
        if (Sha256(content) != sha256)
        {
            throw new CheckFailedException($"{path} is not the file this entry was measured on. SHA-256 is {Sha256(content)}, expected {sha256}.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
        await File.WriteAllBytesAsync(local, content, ct);
        return new ArchiveFile(path, content);
    }

    /// <summary>The content of a file, or null when it does not exist. A failed download is tried three more times.</summary>
    private async Task<byte[]?> DownloadAsync(string path, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using HttpResponseMessage response = await _http.GetAsync(path, ct);
                return response.StatusCode == HttpStatusCode.NotFound
                    ? null
                    : await response.EnsureSuccessStatusCode().Content.ReadAsByteArrayAsync(ct);
            }
            catch (Exception error) when (!ct.IsCancellationRequested && error is HttpRequestException or TaskCanceledException)
            {
                if (attempt == _pauses.Length)
                {
                    throw new IOException($"Cannot download {path}: {error.Message}", error);
                }

                await Task.Delay(_pauses[attempt] * _pause, ct);
            }
        }
    }

    private static string Sha256(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static IEnumerable<string[]> ReadRows(ArchiveFile file, int columns)
    {
        using ZipArchive zip = new(new MemoryStream(file.Content));
        if (zip.Entries.Count != 1 || zip.Entries[0].Length > _largestFile)
        {
            throw new CheckFailedException($"{file.Path} must hold one file of at most {_largestFile} bytes.");
        }

        using StreamReader reader = new(zip.Entries[0].Open());
        for (int line = 0; reader.ReadLine() is { } text; line++)
        {
            string[] row = text.Split(',');
            if (row.Length < columns)
            {
                throw new CheckFailedException($"{file.Path}: line {line + 1} has fewer than {columns} columns.");
            }

            // Some files start with the names of the columns.
            if (line > 0 || char.IsAsciiDigit(text[0]))
            {
                yield return row;
            }
        }
    }

    private static UnixNanos Time(ArchiveFile file, string text)
    {
        long time = (long)Number(file, text);
        return time >= _firstMicroseconds ? UnixNanos.FromMicroseconds(time) : UnixNanos.FromMilliseconds(time);
    }

    private static Price ExactPrice(ArchiveFile file, string text, InstrumentRow terms)
    {
        decimal price = Number(file, text);
        return price % terms.PriceStep == 0m
            ? new Price(price, terms.PriceStep.Scale)
            : throw new CheckFailedException($"{file.Path}: the price {text} is finer than the step {terms.PriceStep} of {terms.Symbol}.");
    }

    private static decimal Number(ArchiveFile file, string text) =>
        decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number)
            ? number
            : throw new CheckFailedException($"{file.Path}: '{text}' is not a number.");
}
