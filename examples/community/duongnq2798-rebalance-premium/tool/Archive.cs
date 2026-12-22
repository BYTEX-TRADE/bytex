using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace RebalancePremium.Tool;

/// <summary>One unbroken run of monthly files, with the digest pinned for all of them together.</summary>
public sealed record Segment(string Symbol, DateOnly First, DateOnly Last, string Sha256)
{
    public IEnumerable<string> Files()
    {
        for (DateOnly month = First; month <= Last; month = month.AddMonths(1))
        {
            yield return $"{Symbol}-4h-{month.ToString("yyyy-MM", CultureInfo.InvariantCulture)}.zip";
        }
    }

    /// <summary>dataset.csv: symbol,first month,last month,sha256.</summary>
    public static IReadOnlyList<Segment> Load(string path) =>
        [.. File.ReadLines(path).Skip(1).Where(l => l.Length > 0).Select(l => l.Split(',')).Select(c => new Segment(c[0], Month(c[1]), Month(c[2]), c[3]))];

    private static DateOnly Month(string text) => DateOnly.ParseExact(text, "yyyy-MM", CultureInfo.InvariantCulture);
}

/// <summary>Turns the public Binance Vision archive into a BYTEX catalog without ever storing a row in the repository.</summary>
public static class Archive
{
    private const string Source = "https://data.binance.vision/data/spot/monthly/klines";
    public const int Connections = 6;
    private const int Attempts = 7;

    public static readonly Venue Venue = new("BINANCE");
    public static readonly SamplingRule Candles = new(4, SamplingMethod.Hour, PriceType.Last);

    /// <summary>
    /// Binance reuses tickers: LUNAUSDT stopped on 2022-05-13 and came back weeks later as a different coin. A hole this
    /// long inside a segment therefore ends the series.
    /// </summary>
    private static readonly TimeSpan NewCoinAfter = TimeSpan.FromDays(3);

    public static CandleSeries Series(string symbol) => new(new MarketKey(new Symbol(symbol), Venue), Candles);

    /// <summary>Downloads what is missing, checks every segment against its pinned digest and rebuilds the catalog.</summary>
    public static async Task<bool> PrepareAsync(string dataset, string work, CancellationToken ct)
    {
        IReadOnlyList<Segment> segments = Segment.Load(dataset);
        string zips = $"{work}/zips";
        await DownloadAsync(segments, zips, ct).ConfigureAwait(false);
        int wrong = 0;
        foreach (Segment segment in segments)
        {
            string digest = Digest(segment, zips);
            if (digest != segment.Sha256)
            {
                wrong++;
                Console.Error.WriteLine($"FAIL {segment.Symbol} {segment.First:yyyy-MM}..{segment.Last:yyyy-MM}: pinned {segment.Sha256}, got {digest}");
            }
        }

        if (wrong > 0)
        {
            Console.Error.WriteLine($"Delete the files of these coins in {zips} and try again. If it repeats, the archive has changed its files.");
            return false;
        }

        Console.WriteLine($"PASS SHA-256 of {segments.Count} segments");
        string catalog = $"{work}/catalog";
        if (Directory.Exists(catalog))
        {
            Directory.Delete(catalog, recursive: true);
        }

        await BuildCatalogAsync(segments, zips, catalog, ct).ConfigureAwait(false);
        return true;
    }

    private static async Task DownloadAsync(IReadOnlyList<Segment> segments, string directory, CancellationToken ct)
    {
        Directory.CreateDirectory(directory);
        using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(1) };
        List<string> missing = [.. segments.SelectMany(s => s.Files()).Where(f => !File.Exists(Path.Combine(directory, f)))];
        Console.WriteLine($"{segments.Sum(s => s.Files().Count())} monthly files, {missing.Count} to download");
        int done = 0;
        await Parallel.ForEachAsync(missing, new ParallelOptions { MaxDegreeOfParallelism = Connections, CancellationToken = ct }, async (file, token) =>
        {
            await SaveAsync(http, $"{Source}/{file.Split('-')[0]}/4h/{file}", Path.Combine(directory, file), token).ConfigureAwait(false);
            if (Interlocked.Increment(ref done) % 200 == 0)
            {
                Console.WriteLine($"  {done} downloaded");
            }
        }).ConfigureAwait(false);
    }

    /// <summary>Downloads a file unless it is there already, so an interrupted command goes on where it stopped.</summary>
    public static async Task SaveAsync(HttpClient http, string url, string target, CancellationToken ct)
    {
        if (!File.Exists(target))
        {
            await File.WriteAllBytesAsync(target + ".part", await GetAsync(http, url, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
            File.Move(target + ".part", target, overwrite: true);
        }
    }

    public static async Task<byte[]> GetAsync(HttpClient http, string url, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return await http.GetByteArrayAsync(new Uri(url), ct).ConfigureAwait(false);
            }
            catch (Exception e) when (attempt < Attempts && !ct.IsCancellationRequested && e is HttpRequestException or TaskCanceledException or IOException)
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Pow(2, attempt - 1)), ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>SHA-256 over one line per file, "name sha256", in month order.</summary>
    private static string Digest(Segment segment, string directory)
    {
        StringBuilder lines = new();
        foreach (string file in segment.Files())
        {
            lines.Append(file).Append(' ').Append(Hex(SHA256.HashData(File.ReadAllBytes(Path.Combine(directory, file))))).Append('\n');
        }

        return Hex(SHA256.HashData(Encoding.UTF8.GetBytes(lines.ToString())));
    }

    private static async Task BuildCatalogAsync(IReadOnlyList<Segment> segments, string zips, string catalog, CancellationToken ct)
    {
        MarketArchive archive = new(catalog);
        foreach (IGrouping<string, Segment> coin in segments.GroupBy(s => s.Symbol, StringComparer.Ordinal))
        {
            List<Row> rows = [];
            foreach (Segment segment in coin)
            {
                long previous = long.MaxValue;
                foreach (Row row in segment.Files().SelectMany(f => Read(Path.Combine(zips, f))))
                {
                    if (row.Open - previous > (long)NewCoinAfter.TotalMilliseconds)
                    {
                        Console.WriteLine($"  {coin.Key}: series ends {UnixNanos.FromMilliseconds(previous)}, the ticker came back as another coin");
                        break;
                    }

                    rows.Add(row);
                    previous = row.Open;
                }
            }

            byte pricePrecision = (byte)rows.Max(r => Math.Max(Math.Max(r.O.Scale, r.H.Scale), Math.Max(r.L.Scale, r.C.Scale)));
            int digits = decimal.Truncate(rows[0].C) == 0m ? 0 : decimal.Truncate(rows[0].C).ToString(CultureInfo.InvariantCulture).Length;
            byte sizePrecision = (byte)(digits == 0 ? 0 : digits + 1);
            CandleSeries series = Series(coin.Key);
            await archive.WriteInstrumentsAsync([Spot(series.MarketKey, coin.Key, pricePrecision, sizePrecision)], ct).ConfigureAwait(false);
            await archive.WriteBarsAsync(rows.Select(r => Bar(series, r, pricePrecision, sizePrecision)), ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Old lot sizes are not archived, so a lot is about a dollar's worth at the coin's first price, close to what the
    /// venue uses. The order size error is well under one part in a hundred.
    /// </summary>
    private static CurrencyPair Spot(MarketKey key, string symbol, byte pricePrecision, byte sizePrecision) => new(new InstrumentSpec
    {
        Id = key,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        BaseCurrency = Currency.FromCode(symbol[..^"USDT".Length]),
        QuoteCurrency = Currencies.USDT,
        PricePrecision = pricePrecision,
        SizePrecision = sizePrecision,
        PriceIncrement = new Price(Step(pricePrecision), pricePrecision),
        SizeIncrement = new Quantity(Step(sizePrecision), sizePrecision),
        MinNotional = new Money(10m, Currencies.USDT),
    });

    private static decimal Step(byte precision) => new(1, 0, 0, false, precision);

    /// <summary>A candle is known only when it closes, so both of its timestamps are its close.</summary>
    private static Bar Bar(CandleSeries series, Row r, byte pricePrecision, byte sizePrecision)
    {
        UnixNanos close = UnixNanos.FromMilliseconds(r.Open).Add(Candles.Interval);
        return new Bar(series, new Price(r.O, pricePrecision), new Price(r.H, pricePrecision), new Price(r.L, pricePrecision), new Price(r.C, pricePrecision),
            new Quantity(decimal.Round(r.V, sizePrecision), sizePrecision), close, close);
    }

    /// <summary>The rows of the one file in the zip; only some of the archive's files start with a header.</summary>
    public static IEnumerable<string> Lines(Stream zip)
    {
        using ZipArchive archive = new(zip);
        using StreamReader reader = new(archive.Entries.Single().Open());
        while (reader.ReadLine() is { } line)
        {
            if (line.Length > 0 && char.IsAsciiDigit(line[0]))
            {
                yield return line;
            }
        }
    }

    private static IEnumerable<Row> Read(string zip)
    {
        foreach (string line in Lines(File.OpenRead(zip)))
        {
            string[] c = line.Split(',');
            long open = long.Parse(c[0], CultureInfo.InvariantCulture);

            // The spot files switched from milliseconds to microseconds in January 2025.
            yield return new Row(open > 100_000_000_000_000 ? open / 1000 : open, Number(c[1]), Number(c[2]), Number(c[3]), Number(c[4]), Number(c[5]));
        }
    }

    /// <summary>Dividing by one with a long scale drops trailing zeros, so the scale is the number of decimals in use.</summary>
    private static decimal Number(string text) => decimal.Parse(text, CultureInfo.InvariantCulture) / 1.0000000000000000000000000000m;

    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

    private readonly record struct Row(long Open, decimal O, decimal H, decimal L, decimal C, decimal V);
}
