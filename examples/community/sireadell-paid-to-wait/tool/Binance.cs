using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Sireadell.PaidToWait.Tool;

/// <summary>
/// Builds the real-data catalog from Binance's public archive: monthly files of hourly candles for spot, the coin-margined
/// quarterly futures and the coin-margined perpetual, and the perpetual's funding. Each is checked against the SHA-256 that
/// Binance publishes beside it before a line of it is read. Needs a network connection and nothing else: no account, no key.
/// </summary>
public static class Binance
{
    private const string Archive = "https://data.binance.vision";

    /// <summary>The months of funding files that Binance publishes for coin-margined perpetuals.</summary>
    private static readonly DateOnly FirstFunding = new(2022, 7, 1);
    private static readonly DateOnly LastFunding = new(2026, 6, 1);

    /// <summary>The last delivery of the judged run. Binance put later futures in its archive after that run.</summary>
    private const string LastDelivery = "2026-12-25";

    public static int Run(Dictionary<string, string> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        MarketArchive catalog = Markets.NewCatalog(Program.Need(options, "catalog"));
        string[] coins = Program.CoinList(options);
        DateOnly from = Month(options.GetValueOrDefault("from", "2023-12"));
        DateOnly to = Month(options.GetValueOrDefault("to", "2026-11"));
        DateOnly spotFrom = Month(options.GetValueOrDefault("spot-from", "2022-09"));
        DateOnly lastDelivery = DateOnly.ParseExact(options.GetValueOrDefault("last-delivery", LastDelivery), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        bool perpetual = options.GetValueOrDefault("perpetual", "yes") == "yes";
        using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("bytex-community-example/1.0");
        Source source = new(http, options.GetValueOrDefault("base", Archive).TrimEnd('/'), Program.Need(options, "out"));

        foreach (string code in coins)
        {
            Write(catalog, source, Markets.Spot(code), $"spot/monthly/klines/{code}USDT/1h/{code}USDT-1h", spotFrom, to, required: false);
            foreach (DateOnly delivery in Markets.Deliveries(from, to.AddMonths(7)).Where(d => d <= lastDelivery))
            {
                // A future trades for about six months. The months before its first file and the ones the archive never got are skipped by name.
                DateOnly last = new(delivery.Year, delivery.Month, 1);
                DateOnly first = last.AddMonths(-6);
                string name = Markets.FutureKey(code, delivery).Symbol.Value;
                Write(catalog, source, Markets.Future(code, delivery), $"futures/cm/monthly/klines/{name}/1h/{name}-1h", first < from ? from : first, last > to ? to : last, required: false);
            }

            if (perpetual)
            {
                DateOnly start = from < FirstFunding ? FirstFunding : from;
                DateOnly end = to > LastFunding ? LastFunding : to;
                Write(catalog, source, Markets.Perp(code), $"futures/cm/monthly/klines/{code}USD_PERP/1h/{code}USD_PERP-1h", start, end, required: true);
                MarketKey market = Markets.PerpKey(code);
                FundingRateUpdate[] payments = [.. source.Lines($"futures/cm/monthly/fundingRate/{code}USD_PERP/{code}USD_PERP-fundingRate", start, end, required: true)
                    .Select(line => Payment(line, market)).OfType<FundingRateUpdate>().OrderBy(p => p.EventTime.Value)];
                Refuse(payments.Select(p => p.EventTime.Value), market);
                catalog.WriteFundingRatesAsync(payments).GetAwaiter().GetResult();
                Console.WriteLine(FormattableString.Invariant($"{market.Symbol} funding: {payments.Length} payments, {Markets.Stamp(payments[0].EventTime.Value)} to {Markets.Stamp(payments[^1].EventTime.Value)}, fingerprint {Print(payments.Select(p => FormattableString.Invariant($"{p.EventTime.Value},{p.Rate}")))}"));
            }
        }

        Console.WriteLine($"{source.Missing.Count} monthly files are not in the archive: {string.Join(", ", source.Missing)}");
        string manifest = Path.Combine(source.Folder, string.Join('-', coins) + ".sha256");
        File.WriteAllText(manifest, string.Join('\n', source.Manifest) + "\n");
        Console.WriteLine($"{source.Manifest.Count} monthly files match Binance's SHA-256; list written to {manifest}, fingerprint {Print(source.Manifest)}; catalog written to {catalog.RootPath}");
        return 0;
    }

    private static void Write(MarketArchive catalog, Source source, Instrument instrument, string path, DateOnly from, DateOnly to, bool required)
    {
        CandleSeries series = Markets.Series(instrument.Id);

        // The archive goes on repeating the last price of a delivered future for a while. Those candles never traded.
        long end = instrument is CryptoFuture future ? future.Expiration.Value : long.MaxValue;
        Bar[] bars = [.. source.Lines(path, from, to, required).Select(line => Candle(line, instrument, series)).OfType<Bar>().Where(b => b.EventTime.Value <= end).OrderBy(b => b.EventTime.Value)];
        if (bars.Length == 0)
        {
            Console.WriteLine($"{instrument.Id.Symbol}: not in the archive");
            return;
        }

        Refuse(bars.Select(b => b.EventTime.Value), instrument.Id);
        catalog.WriteInstrumentsAsync([instrument]).GetAwaiter().GetResult();
        catalog.WriteBarsAsync(bars).GetAwaiter().GetResult();
        int gaps = bars.Zip(bars.Skip(1)).Count(p => p.Second.EventTime.Value - p.First.EventTime.Value != Markets.Hour);
        Console.WriteLine(FormattableString.Invariant($"{instrument.Id.Symbol}: {bars.Length} hourly candles, {Markets.Stamp(bars[0].EventTime.Value)} to {Markets.Stamp(bars[^1].EventTime.Value)}, {gaps} gaps, {bars.Count(b => b.Volume.IsZero)} without a trade, fingerprint {Print(bars.Select(Text))}"));
    }

    /// <summary>
    /// One kline line: open time, open, high, low, close, volume, ... Times are milliseconds, and microseconds in spot files
    /// from 2025. The volume of a coin-margined future is in contracts. The candle is stamped at the end of its hour, which is
    /// how the Engine reads a time bar. A header line, if a file has one, is skipped.
    /// </summary>
    public static Bar? Candle(string line, Instrument instrument, CandleSeries series)
    {
        ArgumentNullException.ThrowIfNull(line);
        ArgumentNullException.ThrowIfNull(instrument);
        string[] f = line.Split(',');
        if (f.Length < 6 || !long.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long open))
        {
            return null;
        }

        UnixNanos at = new(Nanos(open) + Markets.Hour);
        Price Read(int i)
        {
            decimal value = decimal.Parse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture);
            Price price = instrument.MakePrice(value);
            return price.Value == value ? price : throw new InvalidOperationException($"{instrument.Id}: price {f[i]} has more decimals than this importer allows for.");
        }

        return new Bar(series, Read(1), Read(2), Read(3), Read(4), instrument.MakeQuantity(decimal.Parse(f[5], NumberStyles.Float, CultureInfo.InvariantCulture)), at, at);
    }

    /// <summary>One funding line: time, hours since the last payment, rate. The rate is known when it is paid.</summary>
    public static FundingRateUpdate? Payment(string line, MarketKey market)
    {
        ArgumentNullException.ThrowIfNull(line);
        string[] f = line.Split(',');
        if (f.Length < 3 || !long.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long time))
        {
            return null;
        }

        UnixNanos at = new(Nanos(time));
        return new FundingRateUpdate(market, decimal.Parse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture), null, at, at);
    }

    private static long Nanos(long time) => time >= 10_000_000_000_000L ? time * 1_000L : time * 1_000_000L;

    private static void Refuse(IEnumerable<long> times, MarketKey market)
    {
        long last = long.MinValue;
        foreach (long at in times)
        {
            if (at == last)
            {
                throw new InvalidOperationException($"{market}: two lines carry the same time, {at}.");
            }

            last = at;
        }
    }

    private static string Text(Bar b) => FormattableString.Invariant($"{b.EventTime.Value},{b.Open},{b.High},{b.Low},{b.Close},{b.Volume}");

    private static string Print(IEnumerable<string> lines)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string line in lines)
        {
            hash.AppendData(Encoding.UTF8.GetBytes(line + "\n"));
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset())[..16];
    }

    private static DateOnly Month(string text) => DateOnly.ParseExact(text + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The archive: files kept on disk with Binance's checksum beside them, so a rerun needs no network.</summary>
    private sealed class Source(HttpClient http, string address, string folder)
    {
        public string Folder { get; } = folder;

        /// <summary>One line per file, in one order, so that the list itself can be compared by a single hash.</summary>
        public List<string> Manifest { get; } = [];

        public List<string> Missing { get; } = [];

        public IEnumerable<string> Lines(string path, DateOnly from, DateOnly to, bool required)
        {
            List<string> keys = [];
            for (DateOnly month = from; month <= to; month = month.AddMonths(1))
            {
                keys.Add(string.Create(CultureInfo.InvariantCulture, $"{path}-{month:yyyy-MM}.zip"));
            }

            Parallel.ForEach(keys, new ParallelOptions { MaxDegreeOfParallelism = 8 }, Fetch);
            foreach (string key in keys)
            {
                string file = Path.GetFileName(key);
                string zip = Local(key);
                if (!File.Exists(zip))
                {
                    if (required)
                    {
                        throw new InvalidOperationException($"{file} is not in the archive at {address}.");
                    }

                    Missing.Add(file);
                    continue;
                }

                string published = File.ReadAllText(zip + ".CHECKSUM").Split(' ', StringSplitOptions.RemoveEmptyEntries)[0].Trim().ToLowerInvariant();
                string actual = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(zip)));
                if (actual != published)
                {
                    throw new InvalidOperationException($"{file}: SHA-256 {actual} does not match Binance's published {published}. Delete the file and run again.");
                }

                Manifest.Add($"{actual}  {key}");
                using ZipArchive archive = ZipFile.OpenRead(zip);
                foreach (ZipArchiveEntry entry in archive.Entries)
                {
                    using StreamReader reader = new(entry.Open());
                    while (reader.ReadLine() is { } line)
                    {
                        yield return line;
                    }
                }
            }
        }

        private string Local(string key) => Path.Combine(Folder, key.Replace('/', Path.DirectorySeparatorChar));

        /// <summary>Gets a file and its checksum if they are not on disk yet. A file the archive has not leaves nothing behind.</summary>
        private void Fetch(string key)
        {
            string zip = Local(key);
            Directory.CreateDirectory(Path.GetDirectoryName(zip)!);
            if ((!File.Exists(zip) || !File.Exists(zip + ".CHECKSUM")) && Get($"{address}/data/{key}") is { } content)
            {
                File.WriteAllBytes(zip + ".CHECKSUM", Get($"{address}/data/{key}.CHECKSUM") ?? throw new InvalidOperationException($"{key} has no checksum file."));
                File.WriteAllBytes(zip, content);
            }
        }

        /// <summary>The file, or null when the archive says it has none.</summary>
        private byte[]? Get(string url)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return http.GetByteArrayAsync(url).GetAwaiter().GetResult();
                }
                catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
                {
                    return null;
                }
                catch (Exception e) when (attempt < 4 && e is TaskCanceledException or HttpRequestException)
                {
                    Thread.Sleep(TimeSpan.FromSeconds(2 * attempt));
                }
            }
        }
    }
}
