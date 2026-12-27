using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

namespace Sireadell.ThereAndBack.Tool;

/// <summary>One daily candle as Binance wrote it. <see cref="Decimals"/> are those of its prices and of its volume.</summary>
public readonly record struct DayCandle(DateOnly Day, decimal Open, decimal High, decimal Low, decimal Close, decimal Volume, decimal Turnover, (int Price, int Size) Decimals);

/// <summary>One monthly file: its SHA-256 and its candles. Null in place of it means that Binance has no such file.</summary>
public sealed record MonthFile(string Name, string Sha256, IReadOnlyList<DayCandle> Candles);

/// <summary>
/// Binance's public archive of spot candles, monthly files of one candle a day. Each file is checked against the SHA-256
/// that Binance publishes beside it before a line of it is read. No account and no key.
/// </summary>
public sealed class Archive : IDisposable
{
    public const string Official = "https://data.binance.vision";

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(2) };
    private readonly string _base;
    private readonly string _folder;

    public Archive(string folder, string? address)
    {
        _folder = folder;
        _base = (address ?? Official).TrimEnd('/');
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("bytex-community-example/1.0");
    }

    public async Task<MonthFile?> Month(string symbol, DateOnly month)
    {
        string name = string.Create(CultureInfo.InvariantCulture, $"{symbol}-1d-{month:yyyy-MM}.zip");
        string zip = Path.Combine(_folder, symbol, name);
        string url = $"{_base}/data/spot/monthly/klines/{symbol}/1d/{name}";
        Directory.CreateDirectory(Path.GetDirectoryName(zip)!);

        // Binance's checksum file is kept beside the zip, so a rerun checks the same files without the network.
        string checksum = zip + ".CHECKSUM";
        if (!File.Exists(zip) || !File.Exists(checksum))
        {
            if (await Get(url + ".CHECKSUM") is not { } sum || await Get(url) is not { } bytes)
            {
                return null;
            }

            await File.WriteAllBytesAsync(zip, bytes);
            await File.WriteAllBytesAsync(checksum, sum);
        }

        string published = (await File.ReadAllTextAsync(checksum)).Split(' ', StringSplitOptions.RemoveEmptyEntries)[0].Trim().ToLowerInvariant();
        byte[] content = await File.ReadAllBytesAsync(zip);
        string actual = Convert.ToHexStringLower(SHA256.HashData(content));
        if (actual != published)
        {
            throw new InvalidOperationException($"{name}: SHA-256 {actual} does not match Binance's published {published}. Delete the file and run again.");
        }

        List<DayCandle> candles = [];
        using ZipArchive archive = new(new MemoryStream(content));
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            using StreamReader reader = new(await entry.OpenAsync());
            while (await reader.ReadLineAsync() is { } line)
            {
                if (Parse(line) is { } candle)
                {
                    candles.Add(candle);
                }
            }
        }

        return new MonthFile(name, actual, candles);
    }

    /// <summary>
    /// One kline line: open time, open, high, low, close, volume, close time, turnover, ... Times are milliseconds, and
    /// microseconds in files from 2025. A header line, if a file has one, is skipped.
    /// </summary>
    public static DayCandle? Parse(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        string[] f = line.Split(',');
        if (f.Length < 8 || !long.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long time))
        {
            return null;
        }

        DateTime open = DateTimeOffset.FromUnixTimeMilliseconds(time >= 10_000_000_000_000L ? time / 1_000L : time).UtcDateTime;
        decimal Read(int i) => decimal.Parse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture);
        return new DayCandle(DateOnly.FromDateTime(open), Read(1), Read(2), Read(3), Read(4), Read(5), Read(7), (Enumerable.Range(1, 4).Max(i => Decimals(f[i])), Decimals(f[5])));
    }

    private static int Decimals(string number)
    {
        int point = number.IndexOf('.', StringComparison.Ordinal);
        return point < 0 ? 0 : number.TrimEnd('0').Length - point - 1;
    }

    /// <summary>The bytes at an address, or null when nothing is there.</summary>
    private async Task<byte[]?> Get(string url)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using HttpResponseMessage answer = await _http.GetAsync(url);
                if (answer.StatusCode == HttpStatusCode.NotFound)
                {
                    return null;
                }

                answer.EnsureSuccessStatusCode();
                return await answer.Content.ReadAsByteArrayAsync();
            }
            catch (Exception e) when (attempt < 5 && e is TaskCanceledException or HttpRequestException)
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt));
            }
        }
    }

    public void Dispose() => _http.Dispose();
}
