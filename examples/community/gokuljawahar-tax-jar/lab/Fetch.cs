using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace TaxJar.Lab;

/// <summary>Downloads Binance's monthly 4-hour candles, checks each file, and joins them into one CSV per coin.</summary>
internal static class Fetch
{
    private const long FourHoursMs = 4 * 60 * 60 * 1000;

    // Binance's spot files count in microseconds from January 2025 and in milliseconds before that.
    private const long SmallestMicroseconds = 100_000_000_000_000;

    public static async Task RunAsync(string[] coins, string first, string last, string folder)
    {
        DateOnly from = DateOnly.ParseExact(first, "yyyy-MM", CultureInfo.InvariantCulture);
        DateOnly to = DateOnly.ParseExact(last, "yyyy-MM", CultureInfo.InvariantCulture);
        Directory.CreateDirectory(folder);
        using HttpClient http = new();
        StringBuilder checksums = new();
        foreach (string coin in coins)
        {
            List<string> names = [];
            for (DateOnly month = from; month <= to; month = month.AddMonths(1))
            {
                names.Add($"{coin}USDT-4h-{month.ToString("yyyy-MM", CultureInfo.InvariantCulture)}.zip");
            }

            (string Hash, List<string> Rows)[] files = new (string, List<string>)[names.Count];
            await Parallel.ForAsync(0, names.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, ct) =>
            {
                string url = $"https://data.binance.vision/data/spot/monthly/klines/{coin}USDT/4h/{names[i]}";
                byte[] zip = await http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
                string expected = (await http.GetStringAsync(url + ".CHECKSUM", ct).ConfigureAwait(false)).Split(' ')[0];
                string actual = Convert.ToHexStringLower(SHA256.HashData(zip));
                files[i] = actual == expected ? (actual, Rows(zip)) : throw new InvalidDataException($"{names[i]} does not match Binance's checksum.");
            }).ConfigureAwait(false);

            StringBuilder csv = new("timestamp,open,high,low,close,volume\n");
            for (int i = 0; i < names.Count; i++)
            {
                checksums.Append(files[i].Hash).Append("  ").Append(names[i]).Append('\n');
                files[i].Rows.ForEach(r => csv.Append(r).Append('\n'));
            }

            string text = csv.ToString();
            string path = Path.Combine(folder, $"{coin}USDT-4h.csv");
            await File.WriteAllTextAsync(path, text).ConfigureAwait(false);
            Console.WriteLine($"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))}  {Path.GetFileName(path)}  {files.Sum(f => f.Rows.Count)} candles, {names.Count} files checked");
        }

        await File.WriteAllTextAsync(Path.Combine(folder, "binance.sha256"), checksums.ToString()).ConfigureAwait(false);
    }

    internal static List<string> Rows(byte[] zip)
    {
        using ZipArchive archive = new(new MemoryStream(zip));
        using StreamReader reader = new(archive.Entries.Single().Open());
        List<string> rows = [];
        while (reader.ReadLine() is { } line)
        {
            string[] cells = line.Split(',');
            if (!long.TryParse(cells[0], NumberStyles.None, CultureInfo.InvariantCulture, out long opened))
            {
                continue;
            }

            // The engine stamps a candle when it closes; Binance stamps it when it opens.
            long closed = (opened >= SmallestMicroseconds ? opened / 1000 : opened) + FourHoursMs;
            rows.Add(string.Create(CultureInfo.InvariantCulture, $"{closed},{string.Join(',', cells[1..6])}"));
        }

        return rows;
    }
}
