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

namespace Sireadell.FastKnock.Tool;

/// <summary>
/// Builds the real-data catalog from Binance's public archive (data.binance.vision): monthly spot kline files, each
/// checked against the SHA-256 Binance publishes beside it before a single line of it is read. Needs a network
/// connection and nothing else: no account, no key.
/// </summary>
public static class Binance
{
    private const string Archive = "https://data.binance.vision/data/spot/monthly/klines";
    private const long Quarter = 900_000_000_000L;

    /// <summary>
    /// A spot pair as this entry's runs define it: 0.1 % maker and taker (the base tier), and Binance's own lot in
    /// December 2026. XRP is given its older, finer tick of 0.00001 USDT, so that no early price has to be rounded.
    /// </summary>
    public static CurrencyPair Pair(string symbol) => symbol switch
    {
        "BTCUSDT" => Pair(symbol, "BTC", 0.01m, 2, 0.00001m, 5),
        "ETHUSDT" => Pair(symbol, "ETH", 0.01m, 2, 0.0001m, 4),
        "LTCUSDT" => Pair(symbol, "LTC", 0.01m, 2, 0.001m, 3),
        "XRPUSDT" => Pair(symbol, "XRP", 0.00001m, 5, 0.1m, 1),
        _ => throw new ArgumentException($"This importer knows the four markets the entry names, and not {symbol}."),
    };

    private static CurrencyPair Pair(string symbol, string coin, decimal tick, byte pricePrecision, decimal lot, byte sizePrecision) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol(symbol), new Venue("BINANCE")),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currency.FromCode(coin),
        PricePrecision = pricePrecision,
        SizePrecision = sizePrecision,
        PriceIncrement = new Price(tick, pricePrecision),
        SizeIncrement = new Quantity(lot, sizePrecision),
        MinQuantity = new Quantity(lot, sizePrecision),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    public static CandleSeries Series(MarketKey key) => new(key, new SamplingRule(15, SamplingMethod.Minute, PriceType.Last));

    public static int Run(Dictionary<string, string> options)
    {
        string symbol = options.GetValueOrDefault("symbol", "BTCUSDT");
        const string interval = "15m";
        CurrencyPair pair = Pair(symbol);
        string folder = options.GetValueOrDefault("out") ?? throw new ArgumentException("--out (download folder) is required.");
        string catalogPath = options.GetValueOrDefault("catalog") ?? throw new ArgumentException("--catalog is required.");
        DateOnly from = DateOnly.ParseExact(options.GetValueOrDefault("from", "2019-12") + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        DateOnly to = DateOnly.ParseExact(options.GetValueOrDefault("to", "2026-11") + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);

        Directory.CreateDirectory(folder);
        using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("bytex-community-example/1.0");

        CandleSeries series = Series(pair.Id);
        List<Bar> bars = [];
        List<string> manifest = [];
        for (DateOnly month = from; month <= to; month = month.AddMonths(1))
        {
            string name = string.Create(CultureInfo.InvariantCulture, $"{symbol}-{interval}-{month:yyyy-MM}.zip");
            string zip = Path.Combine(folder, name);
            string url = $"{Archive}/{symbol}/{interval}/{name}";
            if (!File.Exists(zip))
            {
                File.WriteAllBytes(zip, http.GetByteArrayAsync(url).GetAwaiter().GetResult());
            }

            // Binance's checksum file is kept beside the zip, so a rerun checks the same files without the network.
            string checksumFile = zip + ".CHECKSUM";
            if (!File.Exists(checksumFile))
            {
                File.WriteAllText(checksumFile, http.GetStringAsync(url + ".CHECKSUM").GetAwaiter().GetResult());
            }

            string published = File.ReadAllText(checksumFile).Split(' ', StringSplitOptions.RemoveEmptyEntries)[0].Trim().ToLowerInvariant();
            string actual = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(zip)));
            if (actual != published)
            {
                throw new InvalidOperationException($"{name}: SHA-256 {actual} does not match Binance's published {published}. Delete the file and run again.");
            }

            manifest.Add($"{actual}  {name}");
            using ZipArchive archive = ZipFile.OpenRead(zip);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                using StreamReader reader = new(entry.Open());
                while (reader.ReadLine() is { } line)
                {
                    if (Parse(line, pair, series) is { } bar)
                    {
                        bars.Add(bar);
                    }
                }
            }
        }

        if (bars.Count == 0)
        {
            throw new InvalidOperationException("The files hold no candles; check --from and --to.");
        }

        bars.Sort((a, b) => a.EventTime.Value.CompareTo(b.EventTime.Value));
        int gaps = 0;
        for (int i = 1; i < bars.Count; i++)
        {
            if (bars[i].EventTime.Value - bars[i - 1].EventTime.Value != Quarter)
            {
                gaps++;
            }
        }

        MarketArchive catalog = new(catalogPath);
        catalog.WriteInstrumentsAsync([pair]).GetAwaiter().GetResult();
        catalog.WriteBarsAsync(bars).GetAwaiter().GetResult();
        File.WriteAllLines(Path.Combine(folder, $"{symbol}.sha256"), manifest);

        StringBuilder print = new();
        foreach (Bar bar in bars)
        {
            print.Append(bar.EventTime.Value.ToString(CultureInfo.InvariantCulture)).Append(',').Append(bar.Open).Append(',').Append(bar.High)
                .Append(',').Append(bar.Low).Append(',').Append(bar.Close).Append(',').Append(bar.Volume).Append('\n');
        }

        string fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(print.ToString())));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{manifest.Count} monthly files verified against Binance's SHA-256; {bars.Count} candles of 15 minutes from {Stamp(bars[0].EventTime)} to {Stamp(bars[^1].EventTime)} (stamped at the end of each candle); {gaps} gaps between consecutive candles"));
        Console.WriteLine($"candle fingerprint (SHA-256 of time,open,high,low,close,volume lines): {fingerprint}");
        Console.WriteLine($"manifest written to {Path.Combine(folder, $"{symbol}.sha256")}; catalog {series} written to {catalog.RootPath}");
        return 0;
    }

    /// <summary>
    /// One kline line: open time, open, high, low, close, volume, close time, ... Times are milliseconds until the end
    /// of 2024 and microseconds from 2025 in Binance's spot archive; both are read. The candle is stamped at the end of
    /// its quarter hour, which is how the Engine reads a time bar. A header line, if a file has one, is skipped.
    /// </summary>
    public static Bar? Parse(string line, Instrument instrument, CandleSeries series)
    {
        string[] f = line.Split(',');
        if (f.Length < 6 || !long.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long open))
        {
            return null;
        }

        long openNanos = open >= 10_000_000_000_000L ? open * 1_000L : open * 1_000_000L;
        UnixNanos at = new(openNanos + Quarter);
        decimal Read(int i) => decimal.Parse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture);
        for (int i = 1; i <= 4; i++)
        {
            if (instrument.MakePrice(Read(i)).Value != Read(i))
            {
                throw new InvalidOperationException($"{instrument.Id}: the price {f[i]} is finer than the tick this entry uses.");
            }
        }

        return new Bar(series, instrument.MakePrice(Read(1)), instrument.MakePrice(Read(2)), instrument.MakePrice(Read(3)),
            instrument.MakePrice(Read(4)), instrument.MakeQuantity(Read(5)), at, at);
    }

    private static string Stamp(UnixNanos at) => at.ToDateTimeOffset().UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
