using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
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
/// Downloads the 15-minute candles of the dollar stablecoins listed against USDT on Binance, or on Gate, and writes a CSV
/// per coin and an Engine catalog. Binance's files are checked against its own checksums. Gate publishes none, so the
/// SHA-256 printed at the end is the check.
/// </summary>
internal static class Program
{
    private const string Archive = "https://data.binance.vision/";
    private const string GateArchive = "https://download.gatedata.org/spot/candlesticks_5m/";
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

    /// <summary>First and last month of each coin in Gate's archive, which ends in May 2024. Some months are missing from it.</summary>
    private static readonly (string Name, string Symbol, string From, string To)[] GateListings =
    [
        ("USDC", "USDC_USDT", "2018-11", "2024-05"),
        ("TUSD", "TUSD_USDT", "2018-11", "2024-05"),
        ("PAX", "PAX_USDT", "2018-09", "2021-08"),
        ("USDP", "USDP_USDT", "2023-06", "2024-05"),
        ("DAI", "DAI_USDT", "2018-09", "2024-05"),
        ("UST", "UST_USDT", "2021-03", "2022-05"),
        ("BUSD", "BUSD_USDT", "2021-04", "2023-12"),
        ("SUSD", "SUSD_USDT", "2021-04", "2024-05"),
        ("HUSD", "HUSD_USDT", "2021-04", "2021-08"),
        ("FRAX", "FRAX_USDT", "2020-12", "2024-05"),
        ("USDD", "USDD_USDT", "2022-05", "2024-05"),
        ("FDUSD", "FDUSD_USDT", "2023-10", "2024-05"),
        ("PYUSD", "PYUSD_USDT", "2023-08", "2024-05"),
        ("USDN", "USDN_USDT", "2022-10", "2023-02"),
        ("FEI", "FEI_USDT", "2021-04", "2024-05"),
        ("OUSD", "OUSD_USDT", "2022-04", "2024-05"),
        ("CUSD", "CUSD_USDT", "2022-05", "2024-05"),
        ("CRVUSD", "CRVUSD_USDT", "2023-08", "2024-05"),
        ("USDG", "USDG_USDT", "2020-09", "2024-03"),
        ("BAC", "BAC_USDT", "2020-12", "2024-05"),
        ("ESD", "ESD_USDT", "2020-12", "2022-11"),
        ("DSD", "DSD_USDT", "2020-12", "2022-04"),
    ];

    /// <summary>Binance took USDC, TUSD and USDP off the exchange from late September 2022 to March 2023.</summary>
    private static bool Paused(string name, string month) =>
        name is "USDC" or "TUSD" or "USDP" && string.CompareOrdinal(month, "2022-10") >= 0 && string.CompareOrdinal(month, "2023-02") <= 0;

    private static async Task<int> Main(string[] args)
    {
        bool gate = args.Length == 2 && args[1] == "gate";
        if (args.Length != 1 && !gate)
        {
            Console.Error.WriteLine("Usage: SafetyInNumbers <output-directory> [gate]");
            return 1;
        }

        (string Name, string Symbol, string From, string To)[] listings = gate ? GateListings : Listings;

        DirectoryInfo output = Directory.CreateDirectory(args[0]);
        MarketArchive catalog = new(Path.Combine(output.FullName, "catalog"));
        if (catalog.Instruments().Count > 0)
        {
            Console.Error.WriteLine($"{catalog.RootPath} already holds data. Delete it or choose another directory.");
            return 1;
        }

        (string Name, string Symbol, string Month)[] files =
            [.. listings.SelectMany(l => Months(l.Name, l.From, l.To, gate).Select(m => (l.Name, l.Symbol, m)))];
        ConcurrentDictionary<(string, string), string[]> rows = new();
        using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };
        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = 12 }, async (file, ct) =>
            rows[(file.Name, file.Month)] = await MonthAsync(http, file.Symbol, file.Month, gate, ct).ConfigureAwait(false)).ConfigureAwait(false);

        using IncrementalHash everything = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach ((string name, _, string from, string to) in listings)
        {
            CurrencyPair instrument = Instrument(name, gate ? "GATE" : "BINANCE");
            CandleSeries series = new(instrument.Id, new SamplingRule(15, SamplingMethod.Minute, PriceType.Last));
            List<Bar> bars = [];
            StringBuilder csv = new("timestamp,open,high,low,close,volume\n");
            IEnumerable<string> lines = Months(name, from, to, gate).SelectMany(m => rows[(name, m)]);
            foreach (string[] cells in (gate ? Quarters(lines) : lines).Select(line => line.Split(',')))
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

        Console.WriteLine($"SHA-256 of the {listings.Length} CSV files in this order: {Convert.ToHexStringLower(everything.GetHashAndReset())}");
        return 0;
    }

    /// <summary>
    /// Several of these coins are delisted, so the venue no longer describes them. They all get the step sizes Binance
    /// uses for USDC today and its standard 0.1% fee.
    /// </summary>
    private static CurrencyPair Instrument(string name, string venue) => new(new InstrumentSpec
    {
        Id = new MarketKey(new Symbol(name + "USDT"), new Venue(venue)),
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

    /// <summary>
    /// Turns Gate's 5-minute rows (time, volume, close, high, low, open) into 15-minute rows laid out like Binance's. Gate
    /// writes no candle when nothing traded and Binance writes a flat one, so gaps of up to a day get flat ones too.
    /// </summary>
    private static List<string> Quarters(IEnumerable<string> lines)
    {
        List<(long Time, decimal Open, decimal High, decimal Low, decimal Close, decimal Volume)> all = [];
        foreach (decimal[] n in lines.Select(l => l.Split(',').Select(c => decimal.Parse(c, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray()).OrderBy(n => n[0]))
        {
            long time = (long)n[0] * 1000 / Quarter * Quarter;
            if (all.Count > 0 && all[^1].Time == time)
            {
                var q = all[^1];
                all[^1] = (time, q.Open, Math.Max(q.High, n[3]), Math.Min(q.Low, n[4]), n[2], q.Volume + n[1]);
                continue;
            }

            if (all.Count > 0 && time - all[^1].Time <= 86_400_000)
            {
                decimal flat = all[^1].Close;
                for (long t = all[^1].Time + Quarter; t < time; t += Quarter)
                {
                    all.Add((t, flat, flat, flat, flat, 0m));
                }
            }

            all.Add((time, n[5], n[3], n[4], n[2], n[1]));
        }

        return [.. all.Select(q => string.Create(CultureInfo.InvariantCulture, $"{q.Time},{Price(q.Open)},{Price(q.High)},{Price(q.Low)},{Price(q.Close)},{Math.Round(q.Volume)}"))];

        static decimal Price(decimal value) => Math.Round(value, 5);
    }

    private static IEnumerable<string> Months(string name, string from, string to, bool gate)
    {
        DateOnly last = DateOnly.ParseExact(to, "yyyy-MM", CultureInfo.InvariantCulture);
        for (DateOnly month = DateOnly.ParseExact(from, "yyyy-MM", CultureInfo.InvariantCulture); month <= last; month = month.AddMonths(1))
        {
            string text = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            if (gate || !Paused(name, text))
            {
                yield return text;
            }
        }
    }

    private static async Task<string[]> MonthAsync(HttpClient http, string symbol, string month, bool gate, CancellationToken ct)
    {
        string url = $"{Archive}data/spot/monthly/klines/{symbol}/15m/{symbol}-15m-{month}.zip";
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (gate)
                {
                    string packed = month.Replace("-", "", StringComparison.Ordinal);
                    using HttpResponseMessage response = await http.GetAsync($"{GateArchive}{packed}/{symbol}-{packed}.csv.gz", ct).ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.NotFound)
                    {
                        return [];
                    }

                    await using Stream body = await response.EnsureSuccessStatusCode().Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                    using StreamReader unpacked = new(new GZipStream(body, CompressionMode.Decompress));
                    return (await unpacked.ReadToEndAsync(ct).ConfigureAwait(false)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                }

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
