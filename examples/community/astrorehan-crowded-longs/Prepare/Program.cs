// Builds the catalog the backtest reads. Prices, funding and the two long/short ratios come from Binance's public archive
// and are checked against data/symbols.csv. Other prices or funding stop the run. Binance still rewrites old ratios of a few
// coins (LITUSDT on 1 January 2027), so other ratios are only reported.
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

const string Entry = "examples/community/astrorehan-crowded-longs";
const string Work = "artifacts/crowded-longs";
const long HourMs = 3_600_000L;
const long DayMs = 24 * HourMs;
const long FillHour = 1;
const string Archive = "https://data.binance.vision/data/futures/um";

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

MarketArchive catalog = new(catalogPath);
// The ratios are one small file per coin and day, so nearly all the time goes into waiting. HTTP/2 lets many requests share a connection.
using HttpClient http = new(new SocketsHttpHandler { MaxConnectionsPerServer = 32, EnableMultipleHttp2Connections = true })
{
    Timeout = TimeSpan.FromSeconds(60),
    DefaultRequestVersion = HttpVersion.Version20,
    DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
};
using SemaphoreSlim downloads = new(256);
Coin[] coins = [.. File.ReadLines($"{Entry}/data/symbols.csv").Skip(1).Select(Coin.Parse)];
(string Prices, string Ratios)[] checksums = new (string, string)[coins.Length];
ConcurrentBag<string> rewritten = [];
int done = 0;

await Parallel.ForEachAsync(Enumerable.Range(0, coins.Length), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, ct) =>
{
    Coin coin = coins[i];
    string[] candleFiles = await Task.WhenAll(coin.Months().Select(m => Fetch($"monthly/klines/{coin.Symbol}/1h/{coin.Symbol}-1h-{m}", ct)));
    candleFiles = [.. candleFiles, .. await MissingDays(coin, candleFiles, ct)];
    string[] fundingFiles = await Task.WhenAll(coin.Months().Select(m => Fetch($"monthly/fundingRate/{coin.Symbol}/{coin.Symbol}-fundingRate-{m}", ct)));
    string ratios = await Ratios(coin, ct);
    checksums[i] = (Checksum([.. candleFiles, .. fundingFiles]), Checksum([ratios]));
    if (!writeChecksums && checksums[i].Prices != coin.PricesChecksum)
    {
        throw new InvalidDataException($"{coin.Symbol}: Binance's prices or funding differ from the ones this entry was run on ({checksums[i].Prices}).");
    }

    if (!writeChecksums && checksums[i].Ratios != coin.RatiosChecksum)
    {
        rewritten.Add(coin.Symbol);
    }

    await WriteCoin(coin.Symbol, Rows(candleFiles), Rows(fundingFiles), ratios, ct);
    Console.Write($"\r{Interlocked.Increment(ref done)}/{coins.Length} coins");
});
Console.WriteLine();

if (writeChecksums)
{
    File.WriteAllText($"{Entry}/data/symbols.csv", "symbol,first,last,first_ratio,last_ratio,sha256_prices,sha256_ratios\n" + string.Concat(coins.Select((c, i) => $"{c.Symbol},{c.First},{c.Last},{c.FirstRatio:yyyy-MM-dd},{c.LastRatio:yyyy-MM-dd},{checksums[i].Prices},{checksums[i].Ratios}\n")));
}

if (!rewritten.IsEmpty)
{
    Console.WriteLine($"Binance has changed its ratios of {string.Join(", ", rewritten.Order(StringComparer.Ordinal))} since this entry was run, so your result may differ. audit.py compares the two.");
}

Console.WriteLine($"Catalog ready in {catalogPath}");
return 0;

async Task WriteCoin(string symbol, List<string[]> candles, List<string[]> funding, string ratios, CancellationToken ct)
{
    // Hours without a trade carry no price of their own.
    candles.RemoveAll(x => Number(x[5]) == 0m);
    byte pricePrecision = (byte)candles.Max(x => Enumerable.Range(1, 4).Max(k => Decimals(x[k])));
    byte sizePrecision = (byte)candles.Max(x => Decimals(x[5]));
    MarketKey perpetual = MarketKey.Parse($"bx-market:v2/BINANCE/{symbol}");
    MarketKey crowd = MarketKey.Parse($"bx-market:v2/CROWD/{symbol}");
    await catalog.WriteInstrumentsAsync([Contract(perpetual, pricePrecision, sizePrecision), Contract(crowd, 8, 0)], ct);

    // Whole days for the decisions, and the one hour in which orders fill. Leaving the other 23 out makes the run ten times
    // faster and changes no fill. audit.py marks the positions with all of them.
    CandleSeries daily = CandleSeries.Parse($"bx-candle:v2/BINANCE/{symbol}/day/1/last/provider");
    await catalog.WriteBarsAsync(candles.GroupBy(x => Milliseconds(x) / DayMs).Select(day =>
        Candle(daily, (day.Key + 1) * DayMs, day.First()[1], day.Max(x => Number(x[2])), day.Min(x => Number(x[3])), day.Last()[4], day.Sum(x => Number(x[5])))), ct);
    CandleSeries hourly = CandleSeries.Parse($"bx-candle:v2/BINANCE/{symbol}/hour/1/last/provider");
    await catalog.WriteBarsAsync(candles.Where(x => Milliseconds(x) % DayMs == FillHour * HourMs).Select(x =>
        Candle(hourly, Milliseconds(x) + HourMs, x[1], Number(x[2]), Number(x[3]), x[4], Number(x[5]))), ct);

    // The archive stamps a payment up to a second after the hour it belongs to.
    await catalog.WriteFundingRatesAsync(funding.Select(x =>
    {
        UnixNanos paid = UnixNanos.FromMilliseconds(Milliseconds(x) / 60_000L * 60_000L);
        return new FundingRateUpdate(perpetual, Number(x[2]), null, paid, paid);
    }), ct);

    // Both ratios of a day in one candle: it opens at the top trader ratio and closes at the accounts ratio, zero for none.
    CandleSeries readings = CandleSeries.Parse($"bx-candle:v2/CROWD/{symbol}/day/1/last/provider");
    await catalog.WriteBarsAsync(ratios.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(',')).Select(x =>
    {
        Price accounts = new(Number(x[1]), 8);
        Price topTraders = new(Number(x[2]), 8);
        (Price low, Price high) = topTraders < accounts ? (topTraders, accounts) : (accounts, topTraders);
        UnixNanos read = UnixNanos.FromDateTime(Day(x[0]).AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        return new Bar(readings, topTraders, high, low, accounts, new Quantity(0m, 0), read, read);
    }), ct);

    Bar Candle(CandleSeries series, long end, string open, decimal high, decimal low, string close, decimal volume) => new(
        series, new Price(Number(open), pricePrecision), new Price(high, pricePrecision), new Price(low, pricePrecision), new Price(Number(close), pricePrecision),
        new Quantity(volume, sizePrecision), UnixNanos.FromMilliseconds(end), UnixNanos.FromMilliseconds(end));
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

// One extracted CSV of the archive, kept on disk so that a second run needs no network. Empty when Binance has no such file.
async Task<string> Fetch(string name, CancellationToken ct)
{
    string path = $"{Work}/raw/{Path.GetFileName(name)}.csv";
    return File.Exists(path) ? await File.ReadAllTextAsync(path, ct) : await Keep(path, await Download(name, ct), ct);
}

// The monthly files lack a few days, most of all 26 to 28 February and 1 and 2 April 2022 for 23 coins. The daily files have
// them. A day on which the coin did not trade is in neither, or has no volume and is dropped later.
async Task<string[]> MissingDays(Coin coin, string[] monthly, CancellationToken ct)
{
    HashSet<long> present = [.. Rows(monthly).Select(x => Milliseconds(x) / DayMs)];
    IEnumerable<DateOnly> days = coin.Months().Select(m => Day($"{m}-01")).SelectMany(m => Enumerable.Range(0, DateTime.DaysInMonth(m.Year, m.Month)).Select(m.AddDays));
    IEnumerable<string> missing = days.Where(d => !present.Contains(d.DayNumber - DateOnly.FromDateTime(DateTime.UnixEpoch).DayNumber)).Select(d => $"{coin.Symbol}-1h-{d:yyyy-MM-dd}");
    string[] files = await Task.WhenAll(missing.Select(name => Fetch($"daily/klines/{coin.Symbol}/1h/{name}", ct)));
    return [.. files.Where(x => x.Length > 0)];
}

// One line per day: the day, the accounts ratio and the top trader ratio, zero for none. Binance has a file for every day with
// a line every five minutes. Only the last line of the evening is kept, or an earlier one after 20:00 if that is blank.
async Task<string> Ratios(Coin coin, CancellationToken ct)
{
    string path = $"{Work}/raw/{coin.Symbol}-ratios.csv";
    if (File.Exists(path))
    {
        return await File.ReadAllTextAsync(path, ct);
    }

    IEnumerable<DateOnly> days = Enumerable.Range(0, coin.LastRatio.DayNumber - coin.FirstRatio.DayNumber + 1).Select(coin.FirstRatio.AddDays);
    string[] lines = await Task.WhenAll(days.Select(async day =>
    {
        string date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string text = await Download($"daily/metrics/{coin.Symbol}/{coin.Symbol}-metrics-{date}", ct);
        string[][] table = [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.Split(','))];
        if (table.Length == 0)
        {
            return string.Empty;
        }

        string[][] evening = [.. table.Skip(1).Where(x => string.CompareOrdinal(x[0], $"{date} 20:00:00") > 0).OrderBy(x => x[0], StringComparer.Ordinal)];
        decimal accounts = Last("count_long_short_ratio");
        decimal topTraders = Last("sum_toptrader_long_short_ratio");
        return accounts + topTraders > 0m ? string.Create(CultureInfo.InvariantCulture, $"{date},{accounts:0.########},{topTraders:0.########}\n") : string.Empty;

        decimal Last(string name)
        {
            int column = Array.IndexOf(table[0], name);
            return evening.Select(x => x[column].Trim('"')).Where(x => x.Length > 0).Select(Number).LastOrDefault(x => x > 0m);
        }
    }));
    return await Keep(path, string.Concat(lines), ct);
}

static async Task<string> Keep(string path, string text, CancellationToken ct)
{
    Directory.CreateDirectory($"{Work}/raw");
    await File.WriteAllTextAsync($"{path}.part", text, ct);
    File.Move($"{path}.part", path, overwrite: true);
    return text;
}

async Task<string> Download(string name, CancellationToken ct)
{
    await downloads.WaitAsync(ct);
    try
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                using HttpResponseMessage response = await http.GetAsync($"{Archive}/{name}.zip", ct);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    return string.Empty;
                }

                response.EnsureSuccessStatusCode();
                using ZipArchive zip = new(await response.Content.ReadAsStreamAsync(ct));
                using StreamReader reader = new(zip.Entries.Single().Open());
                return await reader.ReadToEndAsync(ct);
            }
            catch (Exception e) when (attempt < 6 && e is (HttpRequestException or IOException or TaskCanceledException) && !ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
            }
        }
    }
    finally
    {
        downloads.Release();
    }
}

// Older files of the archive have no header line, newer ones do.
static List<string[]> Rows(string[] files) => [.. files
    .SelectMany(x => x.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    .Where(x => char.IsAsciiDigit(x[0]))
    .Select(x => x.Split(','))
    .OrderBy(x => long.Parse(x[0], CultureInfo.InvariantCulture))
    .DistinctBy(x => x[0])];

static string Checksum(string[] files) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\u0001', files))));

static long Milliseconds(string[] row) => long.Parse(row[0], CultureInfo.InvariantCulture);

static DateOnly Day(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

static int Decimals(string text) => Number(text) is var value ? (value / 1.000000000000000000000000000m).Scale : 0;

static decimal Step(int decimals)
{
    decimal step = 1m;
    for (int i = 0; i < decimals; i++)
    {
        step /= 10m;
    }

    return step;
}

internal sealed record Coin(string Symbol, string First, string Last, DateOnly FirstRatio, DateOnly LastRatio, string PricesChecksum, string RatiosChecksum)
{
    public static Coin Parse(string line)
    {
        string[] parts = line.Split(',');
        return new Coin(parts[0], parts[1], parts[2], DateOnly.Parse(parts[3], CultureInfo.InvariantCulture), DateOnly.Parse(parts[4], CultureInfo.InvariantCulture), parts.ElementAtOrDefault(5) ?? string.Empty, parts.ElementAtOrDefault(6) ?? string.Empty);
    }

    public IEnumerable<string> Months()
    {
        for (DateOnly m = DateOnly.ParseExact(First + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture); ; m = m.AddMonths(1))
        {
            string text = m.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            yield return text;
            if (text == Last)
            {
                yield break;
            }
        }
    }
}
