using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace Sireadell.ThreeTimesHindsight.Tool;

/// <summary>
/// Builds the real-data catalog from Binance's public archive (data.binance.vision): monthly files of spot candles,
/// perpetual candles and funding payments. Each is checked against the SHA-256 Binance publishes beside it before a line
/// of it is read. Needs a network connection and nothing else: no account, no key.
/// </summary>
public static class Binance
{
    private const string Archive = "https://data.binance.vision/data";
    private const long Hour = 3_600_000_000_000L;

    public static int Run(Dictionary<string, string> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        string folder = Program.Need(options, "out");
        MarketArchive catalog = new(Program.Need(options, "catalog"));
        string[] coins = Program.CoinList(options);
        DateOnly from = Month(options.GetValueOrDefault("from", "2020-03"));
        DateOnly to = Month(options.GetValueOrDefault("to", "2026-11"));
        decimal extra = decimal.Parse(options.GetValueOrDefault("extra-fee", "0"), NumberStyles.Float, CultureInfo.InvariantCulture);
        Directory.CreateDirectory(folder);
        using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("bytex-community-example/1.0");

        // One line per file, in one order, so that the list itself can be compared by a single hash.
        List<string> manifest = [];
        foreach (string code in coins)
        {
            Instrument[] pair = [Coins.Spot(code, extra), Coins.Perp(code, extra)];
            catalog.WriteInstrumentsAsync(pair).GetAwaiter().GetResult();
            for (int leg = 0; leg < 2; leg++)
            {
                Instrument instrument = pair[leg];
                CandleSeries series = Coins.Series(instrument.Id);
                string market = leg == 0 ? "spot" : "perp";
                string path = leg == 0 ? "spot/monthly/klines" : "futures/um/monthly/klines";
                List<Bar> bars = [];
                foreach (string line in Lines(http, folder, market, $"{path}/{code}USDT/1h", $"{code}USDT-1h", from, to, manifest))
                {
                    if (Candle(line, instrument, series) is { } bar)
                    {
                        bars.Add(bar);
                    }
                }

                Bar[] ordered = [.. bars.OrderBy(b => b.EventTime.Value)];
                Refuse(ordered.Select(b => b.EventTime.Value), instrument.Id);
                catalog.WriteBarsAsync(ordered).GetAwaiter().GetResult();
                int gaps = ordered.Zip(ordered.Skip(1)).Count(p => p.Second.EventTime.Value - p.First.EventTime.Value != Hour);
                Console.WriteLine(FormattableString.Invariant($"{instrument.Id}: {ordered.Length} hourly candles, {Stamp(ordered[0].EventTime)} to {Stamp(ordered[^1].EventTime)}, {gaps} gaps, fingerprint {Print(ordered.Select(Text))}"));
            }

            List<FundingRateUpdate> payments = [];
            foreach (string line in Lines(http, folder, "funding", $"futures/um/monthly/fundingRate/{code}USDT", $"{code}USDT-fundingRate", from, to, manifest))
            {
                if (Payment(line, pair[1].Id) is { } payment)
                {
                    payments.Add(payment);
                }
            }

            FundingRateUpdate[] inOrder = [.. payments.OrderBy(p => p.EventTime.Value)];
            Refuse(inOrder.Select(p => p.EventTime.Value), pair[1].Id);
            catalog.WriteFundingRatesAsync(inOrder).GetAwaiter().GetResult();
            Console.WriteLine(FormattableString.Invariant($"{pair[1].Id}: {inOrder.Length} funding payments, {Stamp(inOrder[0].EventTime)} to {Stamp(inOrder[^1].EventTime)}, longest wait {inOrder.Zip(inOrder.Skip(1)).Max(p => p.Second.EventTime.Value - p.First.EventTime.Value) / (decimal)Hour:0.#} hours, fingerprint {Print(inOrder.Select(Text))}"));
        }

        string manifestPath = Path.Combine(folder, string.Join('-', coins) + ".sha256");
        File.WriteAllText(manifestPath, string.Join('\n', manifest) + "\n");
        Console.WriteLine(FormattableString.Invariant($"{manifest.Count} monthly files match Binance's SHA-256; list written to {manifestPath}, fingerprint {Print(manifest)}; catalog written to {catalog.RootPath}"));
        return 0;
    }

    private static IEnumerable<string> Lines(HttpClient http, string folder, string market, string path, string name, DateOnly from, DateOnly to, List<string> manifest)
    {
        for (DateOnly month = from; month <= to; month = month.AddMonths(1))
        {
            string file = string.Create(CultureInfo.InvariantCulture, $"{name}-{month:yyyy-MM}.zip");
            string zip = Path.Combine(folder, market, file);
            string url = $"{Archive}/{path}/{file}";
            Directory.CreateDirectory(Path.GetDirectoryName(zip)!);

            // Binance's checksum file is kept beside the zip, so a rerun checks the same files without the network.
            string checksum = zip + ".CHECKSUM";
            if (!File.Exists(zip))
            {
                File.WriteAllBytes(zip, Get(http, url));
            }

            if (!File.Exists(checksum))
            {
                File.WriteAllBytes(checksum, Get(http, url + ".CHECKSUM"));
            }

            string published = File.ReadAllText(checksum).Split(' ', StringSplitOptions.RemoveEmptyEntries)[0].Trim().ToLowerInvariant();
            string actual = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(zip)));
            if (actual != published)
            {
                throw new InvalidOperationException($"{file}: SHA-256 {actual} does not match Binance's published {published}. Delete the file and run again.");
            }

            manifest.Add($"{actual}  {market}/{file}");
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

    private static byte[] Get(HttpClient http, string url)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return http.GetByteArrayAsync(url).GetAwaiter().GetResult();
            }
            catch (Exception e) when (attempt < 4 && (e is TaskCanceledException || (e is HttpRequestException { StatusCode: var status } && status != System.Net.HttpStatusCode.NotFound)))
            {
                Thread.Sleep(TimeSpan.FromSeconds(2 * attempt));
            }
        }
    }

    /// <summary>
    /// One kline line: open time, open, high, low, close, volume, ... Times are milliseconds, and microseconds in spot
    /// files from 2025. The candle is stamped at the end of its hour, which is how the Engine reads a time bar. A header
    /// line, if a file has one, is skipped.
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

        UnixNanos at = new(Nanos(open) + Hour);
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

    private static string Text(FundingRateUpdate p) => FormattableString.Invariant($"{p.EventTime.Value},{p.Rate}");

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

    private static string Stamp(UnixNanos at) => at.ToDateTimeOffset().UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
