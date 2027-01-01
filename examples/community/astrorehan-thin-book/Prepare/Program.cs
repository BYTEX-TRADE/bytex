// Builds the catalog the backtest reads: one-minute candles and funding of both contracts on the days listed in data/days.csv.
// Binance's candles and most of its funding come from its public archive, the rest from the public market data APIs of Binance and Bybit.
// They are checked against data/days.csv. Binance still rewrites old files (ETCUSDT, WIFUSDT and WLDUSDT on 1 January 2027), so other data is reported and does not stop the run.
//
//   dotnet run -c Release --project <this folder> [-- --binance-only] [-- --write-checksums]
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

const string Entry = "examples/community/astrorehan-thin-book";
const string Work = "artifacts/thin-book";
const long MinuteMs = 60_000L;
const long DayMs = 86_400_000L;

if (!Directory.Exists(Entry))
{
    Console.Error.WriteLine("Run this from the repository root.");
    return 1;
}

// Uses nothing but Binance's archive, for countries in which the APIs do not answer.
bool binanceOnly = args.Contains("--binance-only");
bool writeChecksums = args.Contains("--write-checksums");

// The archive has the funding of coin-margined contracts only since then. The API has all of it.
long archived = Midnight("2022-07-01");
string catalogPath = $"{Work}/catalog";
if (Directory.Exists(catalogPath))
{
    Directory.Delete(catalogPath, recursive: true);
}

Directory.CreateDirectory($"{Work}/raw");
MarketArchive catalog = new(catalogPath);
using HttpClient http = new(new SocketsHttpHandler { MaxConnectionsPerServer = 32, AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(60) };
ConcurrentDictionary<string, Pace> paces = new();
Listing[] listings = [.. File.ReadLines($"{Entry}/data/days.csv").Skip(1).Select(Listing.Parse).Where(x => x.Venue == "BINANCE" || !binanceOnly)];
ConcurrentBag<string> changed = [];
int done = 0;
int total = listings.Sum(x => x.Days.Count);
string[] checksums = new string[listings.Length];
string[] archiveChecksums = new string[listings.Length];

await Parallel.ForEachAsync(Enumerable.Range(0, listings.Length), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, ct) =>
{
    Listing listing = listings[i];
    bool binance = listing.Venue == "BINANCE";
    Contract coin = new(listing, listing.Coin + (binance ? "USD_PERP" : "USD"), CoinMargined: true);
    Contract dollar = new(listing, listing.Coin + "USDT", CoinMargined: false);
    string[][] parts = await Task.WhenAll(new[] { coin, dollar }.Select(async contract =>
    {
        string[] candles = await Task.WhenAll(listing.Days.Select(async day =>
        {
            string text = await Keep($"{listing.Venue}-{contract.Symbol}-1m-{day}", () => binance ? BinanceCandles(contract, day, ct) : BybitCandles(contract, day, ct), ct);
            Console.Write($"\r{Interlocked.Increment(ref done) / 2}/{total} days");
            return text;
        }));
        string funding = await Keep($"{listing.Venue}-{contract.Symbol}-funding{(binanceOnly ? "-archive" : string.Empty)}", () => binance ? BinanceFunding(contract, ct) : BybitFunding(contract, ct), ct);
        return (string[])[.. candles, funding];
    }));

    checksums[i] = Checksum([.. parts[0], .. parts[1]]);
    archiveChecksums[i] = binance ? Checksum([.. parts[0][..^1], Join(Lines(parts[0][^1]).Where(x => Milliseconds(x) >= archived).Select(x => $"{x[0]},{x[1]}")), .. parts[1]]) : string.Empty;
    string found = binanceOnly ? archiveChecksums[i] : checksums[i];
    if (!writeChecksums && found != (binanceOnly ? listing.ArchiveChecksum : listing.Checksum))
    {
        changed.Add($"{listing.Venue} {listing.Coin}");
    }

    await Write(coin, parts[0], ct);
    await Write(dollar, parts[1], ct);
});
Console.WriteLine();

if (writeChecksums)
{
    File.WriteAllText($"{Entry}/data/days.csv", "venue,coin,days,sha256,archive_sha256\n" + string.Concat(listings.Select((x, i) => $"{x.Venue},{x.Coin},{x.Spans},{checksums[i]},{archiveChecksums[i]}\n")));
}

if (!changed.IsEmpty)
{
    Console.WriteLine($"The data of {string.Join(", ", changed.Order(StringComparer.Ordinal))} has changed since this entry was run, so your result may differ. Compare it with the figures in the README.");
}

Console.WriteLine($"Catalog ready in {catalogPath}.");
return 0;

// Every text kept on disk has one line per candle, "minute's start in ms,open,high,low,close,volume in coins", or per payment, "time in ms,rate".
async Task Write(Contract contract, string[] texts, CancellationToken ct)
{
    List<string[]> candles = [.. texts[..^1].SelectMany(Lines)];
    List<string[]> funding = [.. Lines(texts[^1])];
    byte pricePrecision = (byte)candles.Max(x => Enumerable.Range(1, 4).Max(k => Decimals(x[k])));
    byte sizePrecision = contract.CoinMargined ? (byte)6 : (byte)Math.Min(candles.Max(x => Decimals(x[5])), 6);
    MarketKey key = MarketKey.Parse($"bx-market:v2/{contract.Listing.Venue}/{contract.Symbol}");
    await catalog.WriteInstrumentsAsync([Perpetual(key, contract.Listing.Coin, pricePrecision, sizePrecision)], ct);
    CandleSeries series = CandleSeries.Parse($"bx-candle:v2/{key.Venue}/{key.Symbol}/minute/1/last/provider");
    await catalog.WriteBarsAsync(candles.Select(x =>
    {
        UnixNanos end = UnixNanos.FromMilliseconds(Milliseconds(x) + MinuteMs);
        return new Bar(series, Price(x[1]), Price(x[2]), Price(x[3]), Price(x[4]), new Quantity(Math.Round(Number(x[5]), sizePrecision), sizePrecision), end, end);
    }), ct);
    if (funding.Count > 0)
    {
        await catalog.WriteFundingRatesAsync(funding.Select(x =>
        {
            UnixNanos paid = UnixNanos.FromMilliseconds(Milliseconds(x));
            return new FundingRateUpdate(key, Number(x[1]), null, paid, paid);
        }), ct);
    }

    Price Price(string text) => new(Number(text), pricePrecision);
}

// Both contracts are booked in dollars. The profit of a coin-margined one is the same number of dollars when it is exchanged on closing.
static CryptoPerpetual Perpetual(MarketKey key, string coin, byte pricePrecision, byte sizePrecision) => new(new InstrumentSpec
{
    Id = key,
    AssetClass = AssetClass.Crypto,
    InstrumentClass = InstrumentClass.Swap,
    BaseCurrency = Currency.FromCode(coin),
    QuoteCurrency = Currencies.USDT,
    SettlementCurrency = Currencies.USDT,
    PricePrecision = pricePrecision,
    SizePrecision = sizePrecision,
    PriceIncrement = new Price(Step(pricePrecision), pricePrecision),
    SizeIncrement = new Quantity(Step(sizePrecision), sizePrecision),
    MarginInit = 0.10m,
    MarginMaint = 0.05m,
});

async Task<string> BinanceCandles(Contract contract, string day, CancellationToken ct)
{
    // Column 5 of a coin-margined file counts contracts, column 7 coins. In a dollar-margined file column 5 counts coins.
    int volume = contract.CoinMargined ? 7 : 5;
    string klines = $"https://data.binance.vision/data/futures/{(contract.CoinMargined ? "cm" : "um")}";
    byte[]? zip = await Get($"{klines}/daily/klines/{contract.Symbol}/1m/{contract.Symbol}-1m-{day}.zip", ct);

    // Some days of 2020 to 2024 are only in the monthly files.
    zip ??= await Get($"{klines}/monthly/klines/{contract.Symbol}/1m/{contract.Symbol}-1m-{day[..7]}.zip", ct);
    long start = Midnight(day);
    return zip is null ? string.Empty : Join(Lines(Unzip(zip)).Where(x => Milliseconds(x) / DayMs * DayMs == start).Select(x => $"{x[0]},{x[1]},{x[2]},{x[3]},{x[4]},{x[volume]}"));
}

async Task<string> BybitCandles(Contract contract, string day, CancellationToken ct)
{
    long start = Midnight(day);
    List<string[]> rows = [];
    foreach (long from in new[] { start, start + (DayMs / 2) })
    {
        using JsonDocument page = await Json($"https://api.bybit.com/v5/market/kline?category={contract.Category}&symbol={contract.Symbol}&interval=1&start={from}&end={from + (DayMs / 2) - 1}&limit=1000", 20, ct);
        rows.AddRange(page.RootElement.GetProperty("result").GetProperty("list").EnumerateArray().Select(x => x.EnumerateArray().Select(y => y.GetString()!).ToArray()));
    }

    // Column 5 of an inverse contract counts dollars, column 6 coins. Linear contracts have them the other way round.
    int volume = contract.CoinMargined ? 6 : 5;
    return Join(rows.Select(x => $"{x[0]},{x[1]},{x[2]},{x[3]},{x[4]},{x[volume]}"));
}

async Task<string> BinanceFunding(Contract contract, CancellationToken ct)
{
    string market = contract.CoinMargined ? "cm" : "um";
    long from = contract.CoinMargined ? archived : 0L;
    byte[]?[] months = await Task.WhenAll(contract.Listing.Days.Where(x => Midnight(x) >= from).Select(x => x[..7]).Distinct()
        .Select(x => Get($"https://data.binance.vision/data/futures/{market}/monthly/fundingRate/{contract.Symbol}/{contract.Symbol}-fundingRate-{x}.zip", ct)));
    List<(long Time, string Rate)> paid = [.. months.OfType<byte[]>().SelectMany(x => Lines(Unzip(x))).Select(x => (Milliseconds(x), x[2]))];
    List<string> older = [.. contract.Listing.Days.Where(x => !binanceOnly && Midnight(x) < from)];
    for (long next = older.Count > 0 ? Midnight(older[0]) : 0L, last = older.Count > 0 ? Midnight(older[^1]) + DayMs : 0L; next < last;)
    {
        using JsonDocument page = await Json($"https://dapi.binance.com/dapi/v1/fundingRate?symbol={contract.Symbol}&startTime={next}&endTime={last}&limit=1000", 100, ct);
        List<(long Time, string Rate)> rows = [.. page.RootElement.EnumerateArray().Select(x => (x.GetProperty("fundingTime").GetInt64(), x.GetProperty("fundingRate").GetString()!))];
        paid.AddRange(rows);
        next = rows.Count < 1000 ? last : rows[^1].Time + 1;
    }

    return Payments(contract.Listing, paid);
}

async Task<string> BybitFunding(Contract contract, CancellationToken ct)
{
    List<(long Time, string Rate)> paid = [];
    foreach (string day in contract.Listing.Days)
    {
        using JsonDocument page = await Json($"https://api.bybit.com/v5/market/funding/history?category={contract.Category}&symbol={contract.Symbol}&startTime={Midnight(day)}&endTime={Midnight(day) + DayMs - 1}&limit=200", 20, ct);
        paid.AddRange(page.RootElement.GetProperty("result").GetProperty("list").EnumerateArray()
            .Select(x => (long.Parse(x.GetProperty("fundingRateTimestamp").GetString()!, CultureInfo.InvariantCulture), x.GetProperty("fundingRate").GetString()!)));
    }

    return Payments(contract.Listing, paid);
}

// Payments on the listed days. Binance stamps them up to a second after the minute they belong to.
static string Payments(Listing listing, IEnumerable<(long Time, string Rate)> paid)
{
    HashSet<long> days = [.. listing.Days.Select(Midnight)];
    return Join(paid.Where(x => days.Contains(x.Time / DayMs * DayMs)).Select(x => $"{x.Time / MinuteMs * MinuteMs},{x.Rate}"));
}

static string Join(IEnumerable<string> lines) =>
    string.Concat(lines.DistinctBy(x => x[..x.IndexOf(',')]).OrderBy(x => long.Parse(x[..x.IndexOf(',')], CultureInfo.InvariantCulture)).Select(x => x + "\n"));

// Kept on disk so that a second run needs no network.
async Task<string> Keep(string name, Func<Task<string>> load, CancellationToken ct)
{
    string path = $"{Work}/raw/{name}.csv";
    if (File.Exists(path))
    {
        return await File.ReadAllTextAsync(path, ct);
    }

    string text = await load();
    await File.WriteAllTextAsync($"{path}.part", text, ct);
    File.Move($"{path}.part", path, overwrite: true);
    return text;
}

async Task<JsonDocument> Json(string url, int pauseMs, CancellationToken ct)
{
    for (int attempt = 1; ; attempt++)
    {
        await paces.GetOrAdd(new Uri(url).Host, _ => new Pace(pauseMs)).Wait(ct);
        JsonDocument page = JsonDocument.Parse(await Get(url, ct) ?? throw new InvalidDataException($"Not found: {url}"));

        // Bybit answers 200 also when it refuses, for example because of too many requests.
        if (page.RootElement.ValueKind == JsonValueKind.Array || page.RootElement.GetProperty("retCode").GetInt32() == 0)
        {
            return page;
        }

        string answer = page.RootElement.GetRawText();
        page.Dispose();
        if (attempt == 8)
        {
            throw new InvalidDataException($"{url}: {answer}");
        }

        await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
    }
}

async Task<byte[]?> Get(string url, CancellationToken ct)
{
    for (int attempt = 1; ; attempt++)
    {
        try
        {
            using HttpResponseMessage response = await http.GetAsync(url, ct);
            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.UnavailableForLegalReasons)
            {
                throw new InvalidDataException($"{new Uri(url).Host} does not answer requests from this country or network. --binance-only needs only data.binance.vision, see the README.");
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

static string Checksum(IEnumerable<string> texts) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(texts))));

static string Unzip(byte[] bytes)
{
    using ZipArchive zip = new(new MemoryStream(bytes));
    using StreamReader reader = new(zip.Entries.Single().Open());
    return reader.ReadToEnd();
}

// Older files of the archive have no header line, newer ones do.
static IEnumerable<string[]> Lines(string text) => text
    .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    .Where(x => char.IsAsciiDigit(x[0]))
    .Select(x => x.Split(','));

static long Midnight(string day) => (DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture).DayNumber - new DateOnly(1970, 1, 1).DayNumber) * DayMs;

static long Milliseconds(string[] row) => long.Parse(row[0], CultureInfo.InvariantCulture);

static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

static int Decimals(string text) => (Number(text) / 1.000000000000000000000000000m).Scale;

static decimal Step(int decimals) => new(1, 0, 0, false, (byte)decimals);

internal sealed record Contract(Listing Listing, string Symbol, bool CoinMargined)
{
    /// <summary>Bybit's word for the kind of contract.</summary>
    public string Category => CoinMargined ? "inverse" : "linear";
}

/// <summary>One line of data/days.csv: the days on which a coin is read, such as "2021-04-17:2021-04-19 2022-05-08".</summary>
internal sealed record Listing(string Venue, string Coin, string Spans, string Checksum, string ArchiveChecksum)
{
    public List<string> Days { get; } = [.. Spans.Split(' ').SelectMany(Expand)];

    public static Listing Parse(string line)
    {
        string[] parts = line.Split(',');
        return new Listing(parts[0], parts[1], parts[2], parts[3], parts.Length > 4 ? parts[4] : string.Empty);
    }

    private static IEnumerable<string> Expand(string span)
    {
        DateOnly[] ends = [.. span.Split(':').Select(x => DateOnly.ParseExact(x, "yyyy-MM-dd", CultureInfo.InvariantCulture))];
        for (DateOnly day = ends[0]; day <= ends[^1]; day = day.AddDays(1))
        {
            yield return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
    }
}

/// <summary>Lets one request through at a time, with a pause after it.</summary>
internal sealed class Pace(int milliseconds)
{
    private readonly SemaphoreSlim _gate = new(1);

    public async Task Wait(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await Task.Delay(milliseconds, ct);
        }
        finally
        {
            _gate.Release();
        }
    }
}
