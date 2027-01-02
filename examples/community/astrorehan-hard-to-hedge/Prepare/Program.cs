// Builds the catalog the backtest reads: one-minute candles and funding of Binance's index futures, and the value of each index at the end of every minute.
// It downloads every month, but the catalog gets only the days listed in data/contracts.csv, those around a signal. audit.py checks that no other is needed.
// Everything comes from Binance's public archive and is checked against data/contracts.csv. Binance still rewrites old files now and then, so other data is
// reported and does not stop the run.
//
//   dotnet run -c Release --project <this folder> [-- --write-checksums]
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

const string Entry = "examples/community/astrorehan-hard-to-hedge";
const string Work = "artifacts/hard-to-hedge";
const string Archive = "https://data.binance.vision/data/futures/um/monthly";
const long MinuteMs = 60_000L;
const long DayMs = 86_400_000L;

if (!Directory.Exists(Entry))
{
    Console.Error.WriteLine("Run this from the repository root.");
    return 1;
}

bool writeChecksums = args.Contains("--write-checksums");
string catalogPath = $"{Work}/catalog";
if (Directory.Exists(catalogPath))
{
    Directory.Delete(catalogPath, recursive: true);
}

Directory.CreateDirectory($"{Work}/raw");
MarketArchive catalog = new(catalogPath);
using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };
using SemaphoreSlim connections = new(8);
string[][] contracts = [.. File.ReadLines($"{Entry}/data/contracts.csv").Skip(1).Select(x => x.Split(','))];
string[] checksums = new string[contracts.Length];
ConcurrentBag<string> changed = [];

await Parallel.ForEachAsync(Enumerable.Range(0, contracts.Length), new ParallelOptions { MaxDegreeOfParallelism = 5 }, async (i, ct) =>
{
    string symbol = contracts[i][0];
    List<string> months = [];
    for (DateOnly month = Month(contracts[i][1]); month <= Month(contracts[i][2]); month = month.AddMonths(1))
    {
        months.Add(month.ToString("yyyy-MM", CultureInfo.InvariantCulture));
    }

    byte[][] candles = await Task.WhenAll(months.Select(x => Fetch($"klines/{symbol}/1m/{symbol}-1m-{x}.zip", $"{symbol}-candles-{x}.zip", ct)));
    byte[][] values = await Task.WhenAll(months.Select(x => Fetch($"indexPriceKlines/{symbol}/1m/{symbol}-1m-{x}.zip", $"{symbol}-index-{x}.zip", ct)));
    byte[][] funding = await Task.WhenAll(months.Select(x => Fetch($"fundingRate/{symbol}/{symbol}-fundingRate-{x}.zip", $"{symbol}-funding-{x}.zip", ct)));

    // The text inside the files is what counts. A zip also contains the time at which it was packed.
    using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    List<Candle>[] rows = [.. new[] { candles, values }.Select(x => Read(x, hash))];
    List<string[]> payments = [.. funding.SelectMany(x => Lines(Extract(x, hash)))];
    checksums[i] = Convert.ToHexStringLower(hash.GetHashAndReset());
    if (!writeChecksums && checksums[i] != contracts[i][3])
    {
        changed.Add(symbol);
    }

    // Minutes without a trade carry no price of their own. An index has no volume at all.
    MarketKey key = MarketKey.Parse($"bx-market:v2/BINANCE/{symbol}");
    HashSet<long> days = [.. Days(contracts[i][4])];
    await Write(key, [.. rows[0].Where(x => x.Volume > 0m && days.Contains(x.Start / DayMs))], ct);
    await Write(MarketKey.Parse($"bx-market:v2/INDEX/{symbol}"), [.. rows[1].Where(x => x.Close > 0m && days.Contains(x.Start / DayMs))], ct);

    // Binance stamps payments up to a second after the minute they belong to.
    await catalog.WriteFundingRatesAsync(payments.Select(x => (Time: long.Parse(x[0], CultureInfo.InvariantCulture) / MinuteMs * MinuteMs, Rate: Number(x[2]))).Where(x => days.Contains(x.Time / DayMs)).Select(x =>
    {
        UnixNanos paid = UnixNanos.FromMilliseconds(x.Time);
        return new FundingRateUpdate(key, x.Rate, null, paid, paid);
    }), ct);
    Console.WriteLine($"{symbol}: {months.Count} months");
});

if (writeChecksums)
{
    File.WriteAllText($"{Entry}/data/contracts.csv", "contract,first,last,sha256,days\n" + string.Concat(contracts.Select((x, i) => $"{x[0]},{x[1]},{x[2]},{checksums[i]},{x[4]}\n")));
}

if (!changed.IsEmpty)
{
    Console.WriteLine($"Binance has changed its data of {string.Join(", ", changed.Order(StringComparer.Ordinal))} since this entry was run, so your result may differ. Compare it with the figures in the README.");
}

Console.WriteLine($"Catalog ready in {catalogPath}.");
return 0;

async Task Write(MarketKey key, List<Candle> candles, CancellationToken ct)
{
    byte pricePrecision = candles.Max(x => Math.Max(Math.Max(x.Open.Scale, x.Close.Scale), Math.Max(x.High.Scale, x.Low.Scale)));
    byte sizePrecision = candles.Max(x => x.Volume.Scale);
    await catalog.WriteInstrumentsAsync([Contract(key, pricePrecision, sizePrecision)], ct);
    CandleSeries series = CandleSeries.Parse($"bx-candle:v2/{key.Venue}/{key.Symbol}/minute/1/last/provider");
    await catalog.WriteBarsAsync(candles.Select(x =>
    {
        UnixNanos end = UnixNanos.FromMilliseconds(x.Start + MinuteMs);
        return new Bar(series, Price(x.Open), Price(x.High), Price(x.Low), Price(x.Close), new Quantity(x.Volume, sizePrecision), end, end);
    }), ct);

    Price Price(decimal value) => new(value, pricePrecision);
}

static CryptoPerpetual Contract(MarketKey key, byte pricePrecision, byte sizePrecision) => new(new InstrumentSpec
{
    Id = key,
    AssetClass = AssetClass.Crypto,
    InstrumentClass = InstrumentClass.Swap,
    BaseCurrency = Currency.FromCode(key.Symbol.Value.Replace("USDT", string.Empty, StringComparison.Ordinal)),
    QuoteCurrency = Currencies.USDT,
    SettlementCurrency = Currencies.USDT,
    PricePrecision = pricePrecision,
    SizePrecision = sizePrecision,
    PriceIncrement = new Price(Step(pricePrecision), pricePrecision),
    SizeIncrement = new Quantity(Step(sizePrecision), sizePrecision),
    MarginInit = 0.10m,
    MarginMaint = 0.05m,
});

// One file of the archive, kept on disk so that a second run needs no network. Empty when Binance has no such file.
async Task<byte[]> Fetch(string address, string name, CancellationToken ct)
{
    string path = $"{Work}/raw/{name}";
    if (File.Exists(path))
    {
        return await File.ReadAllBytesAsync(path, ct);
    }

    await connections.WaitAsync(ct);
    try
    {
        byte[] bytes = await Download($"{Archive}/{address}", ct);
        await File.WriteAllBytesAsync($"{path}.part", bytes, ct);
        File.Move($"{path}.part", path, overwrite: true);
        return bytes;
    }
    finally
    {
        connections.Release();
    }
}

async Task<byte[]> Download(string url, CancellationToken ct)
{
    for (int attempt = 1; ; attempt++)
    {
        try
        {
            using HttpResponseMessage response = await http.GetAsync(url, ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return [];
            }

            response.EnsureSuccessStatusCode();
            return await response.Content.ReadAsByteArrayAsync(ct);
        }
        catch (Exception e) when (attempt < 6 && e is (HttpRequestException or IOException or TaskCanceledException) && !ct.IsCancellationRequested)
        {
            await Task.Delay(TimeSpan.FromSeconds(attempt * 2), ct);
        }
    }
}

// On 12 July 2022 the indexes have no value for 39 minutes. The archive writes "" there.
static List<Candle> Read(byte[][] zips, IncrementalHash hash) =>
    [.. zips.SelectMany(x => Lines(Extract(x, hash))).Where(x => x[4] != "\"\"").Select(x => new Candle(long.Parse(x[0], CultureInfo.InvariantCulture), Number(x[1]), Number(x[2]), Number(x[3]), Number(x[4]), Number(x[5]))).DistinctBy(x => x.Start).OrderBy(x => x.Start)];

static string Extract(byte[] bytes, IncrementalHash hash)
{
    if (bytes.Length == 0)
    {
        return string.Empty;
    }

    using ZipArchive zip = new(new MemoryStream(bytes));
    using MemoryStream text = new();
    using (Stream file = zip.Entries.Single().Open())
    {
        file.CopyTo(text);
    }

    hash.AppendData(text.GetBuffer(), 0, (int)text.Length);
    return System.Text.Encoding.UTF8.GetString(text.GetBuffer(), 0, (int)text.Length);
}

// Older files of the archive have no header line, newer ones do.
static IEnumerable<string[]> Lines(string text) => text
    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Where(x => char.IsAsciiDigit(x[0]))
    .Select(x => x.Split(','));

// "2021-06-20:2021-06-25 2021-07-01:2021-07-04", counted in days from 1 January 1970.
static IEnumerable<long> Days(string spans) => spans.Split(' ').Select(x => x.Split(':').Select(y => DateOnly.ParseExact(y, "yyyy-MM-dd", CultureInfo.InvariantCulture).DayNumber - new DateOnly(1970, 1, 1).DayNumber).ToArray())
    .SelectMany(x => Enumerable.Range(x[0], x[1] - x[0] + 1)).Select(x => (long)x);

static DateOnly Month(string text) => DateOnly.ParseExact(text + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture);

// Without zeros at the end, so that the scale is the number of decimals needed.
static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture) / 1.000000000000000000000000000m;

static decimal Step(int decimals) => new(1, 0, 0, false, (byte)decimals);

/// <summary>One line of a candle file. The time is the start of the minute in milliseconds.</summary>
internal readonly record struct Candle(long Start, decimal Open, decimal High, decimal Low, decimal Close, decimal Volume);
