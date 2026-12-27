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

namespace Sireadell.FirstHighInAWeek.Tool;

/// <summary>
/// Builds the real-data catalog from Binance's public archive (data.binance.vision): monthly spot or USDT-margined
/// perpetual kline files, each checked against the SHA-256 Binance publishes beside it before a single line of it is read. Needs a network
/// connection and nothing else - no account, no key.
/// </summary>
public static class Binance
{
    private const string Spot = "https://data.binance.vision/data/spot/monthly/klines";
    private const string Futures = "https://data.binance.vision/data/futures/um/monthly/klines";

    /// <summary>
    /// BTC/USDT or ETH/USDT on Binance spot: 0.01 USDT tick, a lot of 0.00001 BTC or 0.0001 ETH, 0.1 % maker and taker
    /// (the base tier).
    /// </summary>
    public static CurrencyPair Pair(string symbol, string marketName, bool trades)
    {
        (Currency coin, byte precision, decimal lot) = symbol switch
        {
            "BTCUSDT" => (Currencies.BTC, (byte)5, 0.00001m),
            "ETHUSDT" => (Currencies.ETH, (byte)4, 0.0001m),
            _ => throw new ArgumentException($"This importer knows BTCUSDT and ETHUSDT, not {symbol}.", nameof(symbol)),
        };
        return new CurrencyPair(new InstrumentSpec
        {
            Id = new MarketKey(new Symbol(marketName), new Venue("BINANCE")),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            QuoteCurrency = Currencies.USDT,
            BaseCurrency = coin,
            PricePrecision = 2,
            SizePrecision = precision,
            PriceIncrement = new Price(0.01m, 2),
            SizeIncrement = new Quantity(lot, precision),
            MinQuantity = new Quantity(lot, precision),
            MakerFee = 0.001m,
            TakerFee = 0.001m,
        });
    }

    /// <summary>The USDT-margined perpetual. The strategy that uses it only reads its price.</summary>
    public static CryptoPerpetual Perp(string symbol, string marketName) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol(marketName), new Venue("BINANCE")),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = symbol == "ETHUSDT" ? Currencies.ETH : Currencies.BTC,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = 2,
        SizePrecision = 3,
        PriceIncrement = new Price(0.01m, 2),
        SizeIncrement = new Quantity(0.001m, 3),
        MinQuantity = new Quantity(0.001m, 3),
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
    });

    public static int Run(Dictionary<string, string> options)
    {
        string symbol = options.GetValueOrDefault("symbol", "BTCUSDT");
        const string interval = "1h";
        bool perp = options.GetValueOrDefault("market", "spot") == "um";
        bool trades = options.GetValueOrDefault("volume", "coins") == "trades";
        string archiveUrl = perp ? Futures : Spot;
        string marketName = perp ? symbol + "-PERP" : trades ? symbol + "-TRADES" : symbol;
        Instrument pair = perp ? Perp(symbol, marketName) : Pair(symbol, marketName, trades);
        string folder = options.GetValueOrDefault("out") ?? throw new ArgumentException("--out (download folder) is required.");
        string catalogPath = options.GetValueOrDefault("catalog") ?? throw new ArgumentException("--catalog is required.");
        DateOnly from = DateOnly.ParseExact(options.GetValueOrDefault("from", "2018-01") + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        DateOnly to = DateOnly.ParseExact(options.GetValueOrDefault("to", "2026-11") + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);
        Directory.CreateDirectory(folder);
        using HttpClient http = new() { Timeout = TimeSpan.FromMinutes(2) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("bytex-community-example/1.0");

        CandleSeries series = new(pair.Id, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
        List<Bar> bars = [];
        List<string> manifest = [];
        for (DateOnly month = from; month <= to; month = month.AddMonths(1))
        {
            string name = string.Create(CultureInfo.InvariantCulture, $"{symbol}-{interval}-{month:yyyy-MM}.zip");
            string zip = Path.Combine(folder, name);
            string url = $"{archiveUrl}/{symbol}/{interval}/{name}";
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
                    if (Parse(line, pair, series, trades) is { } bar)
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
            if (bars[i].EventTime.Value - bars[i - 1].EventTime.Value != 3_600_000_000_000L)
            {
                gaps++;
            }
        }

        List<string> missing = [];
        for (int i = 1; i < bars.Count; i++)
        {
            for (long t = bars[i - 1].EventTime.Value + 3_600_000_000_000L; t < bars[i].EventTime.Value; t += 3_600_000_000_000L)
            {
                missing.Add(Stamp(new UnixNanos(t)));
            }
        }

        File.WriteAllLines(Path.Combine(folder, $"{marketName}.missing-hours.txt"), missing);
        string manifestPath = Path.Combine(folder, $"{marketName}.sha256");
        MarketArchive catalog = new(catalogPath);
        catalog.WriteInstrumentsAsync([pair]).GetAwaiter().GetResult();
        catalog.WriteBarsAsync(bars).GetAwaiter().GetResult();
        File.WriteAllLines(manifestPath, manifest);

        StringBuilder print = new();
        foreach (Bar bar in bars)
        {
            print.Append(bar.EventTime.Value.ToString(CultureInfo.InvariantCulture)).Append(',').Append(bar.Open).Append(',').Append(bar.High)
                .Append(',').Append(bar.Low).Append(',').Append(bar.Close).Append(',').Append(bar.Volume).Append('\n');
        }

        string fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(print.ToString())));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{manifest.Count} monthly files verified against Binance's SHA-256; {bars.Count} hourly candles from {Stamp(bars[0].EventTime)} to {Stamp(bars[^1].EventTime)} (stamped at the end of each hour); {gaps} gaps between consecutive candles"));
        Console.WriteLine($"candle fingerprint (SHA-256 of time,open,high,low,close,volume lines): {fingerprint}");
        Console.WriteLine($"manifest written to {manifestPath}; catalog {series} written to {catalog.RootPath}");
        return 0;
    }

    /// <summary>
    /// One kline line: open time, open, high, low, close, volume, close time, ... Times are milliseconds until the end
    /// of 2024 and microseconds from 2025 in Binance's spot archive; both are read. The candle is stamped at the end of
    /// its hour, which is how the Engine reads a time bar. A header line, if a file has one, is skipped.
    /// </summary>
    public static Bar? Parse(string line, Instrument instrument, CandleSeries series, bool trades)
    {
        string[] f = line.Split(',');
        if (f.Length < 6 || !long.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long open))
        {
            return null;
        }

        long openNanos = open >= 10_000_000_000_000L ? open * 1_000L : open * 1_000_000L;
        UnixNanos at = new(openNanos + 3_600_000_000_000L);
        decimal Read(int i) => decimal.Parse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture);
        return new Bar(series, instrument.MakePrice(Read(1)), instrument.MakePrice(Read(2)), instrument.MakePrice(Read(3)),
            instrument.MakePrice(Read(4)), instrument.MakeQuantity(Read(trades ? 8 : 5)), at, at);
    }

    private static string Stamp(UnixNanos at) => at.ToDateTimeOffset().UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
}
