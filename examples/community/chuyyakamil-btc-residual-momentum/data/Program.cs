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

// Usage: PrepareData <work-directory> <manifest.csv> [--write-manifest]
// Downloads Binance USD-M archives, checks them against Binance's checksums and the manifest, builds the catalog.

const string Archive = "https://data.binance.vision/data/futures/um/monthly/";
string[] symbols =
[
    "BTCUSDT", "ETHUSDT", "XRPUSDT", "LTCUSDT", "LINKUSDT", "BCHUSDT", "YFIUSDT", "SUSHIUSDT",
    "XLMUSDT", "ADAUSDT", "EOSUSDT", "BNBUSDT", "DOTUSDT", "UNIUSDT", "ZILUSDT", "EGLDUSDT",
];
DateOnly firstMonth = new(2020, 10, 1);
DateOnly lastMonth = new(2026, 11, 1);

if (args.Length < 2)
{
    Console.Error.WriteLine("Usage: PrepareData <work-directory> <manifest.csv> [--write-manifest]");
    return 2;
}

string raw = Path.Combine(args[0], "raw");
string catalogPath = Path.Combine(args[0], "catalog");
if (Directory.Exists(catalogPath))
{
    Console.Error.WriteLine($"{catalogPath} already exists. Delete it to rebuild.");
    return 2;
}

Directory.CreateDirectory(raw);
using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };

List<string> manifest = ["symbol,kind,files,first_month,last_month,sha256_of_checksums"];
Dictionary<(string Symbol, string Kind), List<string>> files = [];
foreach (string symbol in symbols)
{
    foreach (string kind in new[] { "klines", "fundingRate" })
    {
        List<DateOnly> months = [];
        for (DateOnly m = firstMonth; m <= lastMonth; m = m.AddMonths(1))
        {
            months.Add(m);
        }

        (DateOnly Month, string? Path, string? Hash)[] fetched = new (DateOnly, string?, string?)[months.Count];
        await Parallel.ForAsync(0, months.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, ct) =>
        {
            (string? path, string? hash) = await FetchAsync(symbol, kind, months[i], ct);
            fetched[i] = (months[i], path, hash);
        });

        var present = fetched.Where(f => f.Path is not null).ToList();
        string digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(string.Join('\n', present.Select(f => f.Hash)))));
        manifest.Add(string.Create(CultureInfo.InvariantCulture, $"{symbol},{kind},{present.Count},{present[0].Month:yyyy-MM},{present[^1].Month:yyyy-MM},{digest}"));
        files[(symbol, kind)] = present.Select(f => f.Path!).ToList();
        Console.WriteLine(manifest[^1]);
    }
}

if (args.Contains("--write-manifest"))
{
    await File.WriteAllTextAsync(args[1], string.Join('\n', manifest) + "\n");
}
else if (!(await File.ReadAllLinesAsync(args[1])).SequenceEqual(manifest))
{
    Console.Error.WriteLine("The downloaded files are not the ones the published results were made from.");
    return 1;
}

MarketArchive catalog = new(catalogPath);
foreach (string symbol in symbols)
{
    // open_time, open, high, low, close, volume, ...
    List<decimal[]> rows = files[(symbol, "klines")]
        .SelectMany(ReadRows)
        .Select(r => r.Take(6).Select(Number).ToArray())
        .Where(r => r[5] > 0m)
        .ToList();
    byte priceDigits = (byte)rows.Max(r => r[1..5].Max(Digits));
    byte sizeDigits = (byte)rows.Max(r => Digits(r[5]));
    MarketKey key = new(new Symbol(symbol), new Venue("BINANCE"));
    CryptoPerpetual instrument = new(new InstrumentSpec
    {
        Id = key,
        RawSymbol = new Symbol(symbol),
        AssetClass = AssetClass.Crypto,
        InstrumentClass = InstrumentClass.Swap,
        BaseCurrency = Currency.FromCode(symbol[..^4]),
        QuoteCurrency = Currency.FromCode("USDT"),
        SettlementCurrency = Currency.FromCode("USDT"),
        PricePrecision = priceDigits,
        SizePrecision = sizeDigits,
        PriceIncrement = new Price(Step(priceDigits), priceDigits),
        SizeIncrement = new Quantity(Step(sizeDigits), sizeDigits),
        MarginInit = 0.05m,
        MarginMaint = 0.025m,
        MakerFee = 0.0002m,
        TakerFee = 0.0005m,
    });

    CandleSeries series = CandleSeries.Parse($"bx-candle:v2/BINANCE/{symbol}/hour/4/last/provider");
    List<Bar> bars = rows.Select(r =>
    {
        // The archive stamps a bar with its open. A strategy may only see it once it has closed.
        UnixNanos close = UnixNanos.FromMilliseconds((long)r[0]).Add(TimeSpan.FromHours(4));
        return new Bar(series, new Price(r[1], priceDigits), new Price(r[2], priceDigits), new Price(r[3], priceDigits), new Price(r[4], priceDigits), new Quantity(r[5], sizeDigits), close, close);
    }).ToList();

    // calc_time, interval_hours, rate
    List<FundingRateUpdate> funding = files[(symbol, "fundingRate")].SelectMany(ReadRows).Select(r =>
    {
        UnixNanos at = UnixNanos.FromMilliseconds((long)Number(r[0]));
        return new FundingRateUpdate(key, Number(r[2]), null, at, at);
    }).ToList();

    await catalog.WriteInstrumentsAsync([instrument]);
    await catalog.WriteBarsAsync(bars);
    await catalog.WriteFundingRatesAsync(funding);
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{symbol}: {bars.Count} bars to {bars[^1].EventTime}, {funding.Count} funding rates, {priceDigits} price and {sizeDigits} size digits"));
}

return 0;

async Task<(string? Path, string? Hash)> FetchAsync(string symbol, string kind, DateOnly month, CancellationToken ct)
{
    string tag = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
    (string folder, string name) = kind == "klines"
        ? ($"klines/{symbol}/4h/", $"{symbol}-4h-{tag}.zip")
        : ($"fundingRate/{symbol}/", $"{symbol}-fundingRate-{tag}.zip");
    string path = Path.Combine(raw, name);
    if (!File.Exists(path + ".CHECKSUM"))
    {
        byte[]? checksum = await GetAsync(Archive + folder + name + ".CHECKSUM", ct);
        if (checksum is null)
        {
            return (null, null);
        }

        await File.WriteAllBytesAsync(path, await GetAsync(Archive + folder + name, ct) ?? throw new InvalidDataException($"{name} is missing."), ct);
        await File.WriteAllBytesAsync(path + ".CHECKSUM", checksum, ct);
    }

    string expected = (await File.ReadAllTextAsync(path + ".CHECKSUM", ct)).Split(' ')[0];
    string actual = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(path, ct)));
    return actual == expected ? (path, actual) : throw new InvalidDataException($"{name} does not match its checksum.");
}

async Task<byte[]?> GetAsync(string url, CancellationToken ct)
{
    for (int attempt = 1; ; attempt++)
    {
        try
        {
            using HttpResponseMessage response = await http.GetAsync(new Uri(url), ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsByteArrayAsync(ct);
        }
        catch (Exception e) when (attempt < 5 && e is (HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(attempt * 2), ct);
        }
    }
}

// Older files have no header line.
static IEnumerable<string[]> ReadRows(string path)
{
    using ZipArchive zip = ZipFile.OpenRead(path);
    using StreamReader reader = new(zip.Entries.Single().Open());
    while (reader.ReadLine() is { } line)
    {
        if (line.Length > 0 && char.IsAsciiDigit(line[0]))
        {
            yield return line.Split(',');
        }
    }
}

static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

static int Digits(decimal value) => (value / 1.0000000000000000000000000000m).Scale;

static decimal Step(int digits) => new(1, 0, 0, false, (byte)digits);
