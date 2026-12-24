using System.Collections.Concurrent;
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

namespace Square4.SafetyInNumbers;

/// <summary>
/// Downloads the 15-minute candles of every dollar stablecoin Binance has listed against USDT, checks each file against
/// Binance's own checksum, and writes a CSV per coin and an Engine catalog.
/// </summary>
internal static class Program
{
    private const string Archive = "https://data.binance.vision/";
    private const long Quarter = 900_000;

    /// <summary>First and last month of each listing in Binance's archive. USDS is two different coins that used one symbol.</summary>
    private static readonly (string Name, string Symbol, string From, string To)[] Listings =
    [
        ("TUSD", "TUSDUSDT", "2018-05", "2026-11"),
        ("PAX", "PAXUSDT", "2018-10", "2021-09"),
        ("USDC", "USDCUSDT", "2018-12", "2026-11"),
        ("USDS2019", "USDSUSDT", "2019-02", "2020-06"),
        ("USDSB", "USDSBUSDT", "2019-06", "2019-09"),
        ("BUSD", "BUSDUSDT", "2019-09", "2023-12"),
        ("DAI", "DAIUSDT", "2020-07", "2020-08"),
        ("SUSD", "SUSDUSDT", "2020-12", "2022-04"),
        ("USDP", "USDPUSDT", "2021-09", "2026-09"),
        ("UST", "USTUSDT", "2021-12", "2022-05"),
        ("FDUSD", "FDUSDUSDT", "2023-07", "2026-11"),
        ("XUSD", "XUSDUSDT", "2025-03", "2026-11"),
        ("USD1", "USD1USDT", "2025-05", "2026-11"),
        ("BFUSD", "BFUSDUSDT", "2025-08", "2026-11"),
        ("USDE", "USDEUSDT", "2025-09", "2026-11"),
        ("U", "UUSDT", "2026-01", "2026-11"),
        ("RLUSD", "RLUSDUSDT", "2026-01", "2026-11"),
        ("USDS", "USDSUSDT", "2026-04", "2026-11"),
        ("RWUSD", "RWUSDUSDT", "2026-10", "2026-11"),
    ];

    /// <summary>Binance took USDC, TUSD and USDP off the exchange from late September 2022 to March 2023.</summary>
    private static bool Paused(string name, string month) =>
        name is "USDC" or "TUSD" or "USDP" && string.CompareOrdinal(month, "2022-10") >= 0 && string.CompareOrdinal(month, "2023-02") <= 0;

    private static async Task<int> Main(string[] args)
    {
        if (args.Length != 1)
        {
            Console.Error.WriteLine("Usage: SafetyInNumbers <output-directory>");
            return 1;
        }

        DirectoryInfo output = Directory.CreateDirectory(args[0]);
        MarketArchive catalog = new(Path.Combine(output.FullName, "catalog"));
        if (catalog.Instruments().Count > 0)
        {
            Console.Error.WriteLine($"{catalog.RootPath} already holds data. Delete it or choose another directory.");
            return 1;
        }

        (string Name, string Symbol, string Month)[] files =
            [.. Listings.SelectMany(l => Months(l.Name, l.From, l.To).Select(m => (l.Name, l.Symbol, m)))];
        ConcurrentDictionary<(string, string), string[]> rows = new();
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };
        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = 12 }, async (file, ct) =>
            rows[(file.Name, file.Month)] = await MonthAsync(http, file.Symbol, file.Month, ct).ConfigureAwait(false)).ConfigureAwait(false);

        using IncrementalHash everything = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach ((string name, _, string from, string to) in Listings)
        {
            CurrencyPair instrument = Instrument(name);
            CandleSeries series = new(instrument.Id, new SamplingRule(15, SamplingMethod.Minute, PriceType.Last));
            List<Bar> bars = [];
            StringBuilder csv = new("timestamp,open,high,low,close,volume\n");
            foreach (string[] cells in Months(name, from, to).SelectMany(m => rows[(name, m)]).Select(line => line.Split(',')))
            {
                // Binance changed its archive from milliseconds to microseconds in 2025, and it labels a candle with its
                // opening time. The Engine delivers a candle at the time it is given, so that has to be the closing time.
                long opened = long.Parse(cells[0], CultureInfo.InvariantCulture);
                long closed = (opened > 100_000_000_000_000 ? opened / 1000 : opened) + Quarter;
                UnixNanos time = UnixNanos.FromMilliseconds(closed);
                if (bars.Count > 0 && time <= bars[^1].CreatedTime)
                {
                    throw new InvalidDataException($"{name}: candles out of order at {time.ToDateTimeUtc():s}");
                }

                decimal[] n = [.. cells[1..6].Select(c => decimal.Parse(c, CultureInfo.InvariantCulture))];
                bars.Add(new Bar(series, instrument.MakePrice(n[0]), instrument.MakePrice(n[1]), instrument.MakePrice(n[2]), instrument.MakePrice(n[3]), instrument.MakeQuantity(n[4]), time, time));
                csv.Append(CultureInfo.InvariantCulture, $"{closed},{cells[1]},{cells[2]},{cells[3]},{cells[4]},{cells[5]}\n");
            }

            byte[] text = Encoding.UTF8.GetBytes(csv.ToString());
            everything.AppendData(text);
            await File.WriteAllBytesAsync(Path.Combine(output.FullName, $"{name}.csv"), text).ConfigureAwait(false);
            await catalog.WriteInstrumentsAsync([instrument]).ConfigureAwait(false);
            await catalog.WriteBarsAsync(bars).ConfigureAwait(false);
            Console.WriteLine($"{name,-9}{bars.Count,8} candles  {bars[0].CreatedTime.ToDateTimeUtc():yyyy-MM-dd} to {bars[^1].CreatedTime.ToDateTimeUtc():yyyy-MM-dd}");
        }

        Console.WriteLine($"SHA-256 of the {Listings.Length} CSV files in this order: {Convert.ToHexStringLower(everything.GetHashAndReset())}");
        return 0;
    }

    /// <summary>
    /// Several of these coins are delisted, so the venue no longer describes them. They all get the step sizes Binance
    /// uses for USDC today and its standard 0.1% fee.
    /// </summary>
    private static CurrencyPair Instrument(string name) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol(name + "USDT"), new Venue("BINANCE")),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Spot,
        QuoteCurrency = Currencies.USDT,
        BaseCurrency = Currency.FromCode(name),
        PricePrecision = 5,
        SizePrecision = 0,
        PriceIncrement = new Price(0.00001m, 5),
        SizeIncrement = new Quantity(1m, 0),
        MinQuantity = new Quantity(1m, 0),
        MakerFee = 0.001m,
        TakerFee = 0.001m,
    });

    private static IEnumerable<string> Months(string name, string from, string to)
    {
        DateOnly last = DateOnly.ParseExact(to, "yyyy-MM", CultureInfo.InvariantCulture);
        for (DateOnly month = DateOnly.ParseExact(from, "yyyy-MM", CultureInfo.InvariantCulture); month <= last; month = month.AddMonths(1))
        {
            string text = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            if (!Paused(name, text))
            {
                yield return text;
            }
        }
    }

    private static async Task<string[]> MonthAsync(HttpClient http, string symbol, string month, CancellationToken ct)
    {
        string url = $"{Archive}data/spot/monthly/klines/{symbol}/15m/{symbol}-15m-{month}.zip";
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                byte[] zip = await http.GetByteArrayAsync(url, ct).ConfigureAwait(false);
                string checksum = await http.GetStringAsync(url + ".CHECKSUM", ct).ConfigureAwait(false);
                if (!checksum.StartsWith(Convert.ToHexStringLower(SHA256.HashData(zip)), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"{url} does not match Binance's checksum");
                }

                using ZipArchive archive = new(new MemoryStream(zip));
                using StreamReader reader = new(archive.Entries.Single().Open());
                string text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                return [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(line => char.IsAsciiDigit(line[0]))];
            }
            catch (Exception e) when (attempt < 5 && !ct.IsCancellationRequested && e is HttpRequestException or IOException or OperationCanceledException or InvalidDataException)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2), ct).ConfigureAwait(false);
            }
        }
    }
}
