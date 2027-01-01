// Builds the catalog the backtest reads. Prices, funding and the index price come from Binance's public archive and are checked
// against data/symbols.csv. Binance still rewrites old files now and then, so other data is reported and does not stop the run.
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

const string Entry = "examples/community/astrorehan-dominance-gamma";
const string Work = "artifacts/dominance-gamma";
const string IndexContract = "BTCDOMUSDT";
const long HourMs = 3_600_000L;
const string Archive = "https://data.binance.vision/data/futures/um";

// The monthly files lack these days, of some coins and of the index price. The daily files have them.
string[] holes = ["2022-02-26", "2022-02-27", "2022-02-28", "2022-04-01", "2022-04-02"];
string[] indexHoles = ["2022-07-31", "2022-10-02", "2023-02-24", "2026-06-29"];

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
using HttpClient http = new(new SocketsHttpHandler { MaxConnectionsPerServer = 32 }) { Timeout = TimeSpan.FromSeconds(60) };
using SemaphoreSlim downloads = new(32);
Coin[] coins = [.. File.ReadLines($"{Entry}/data/symbols.csv").Skip(1).Select(Coin.Parse)];
string[] checksums = new string[coins.Length];
ConcurrentBag<string> rewritten = [];
int done = 0;
int noFunding = 0;

await Parallel.ForEachAsync(Enumerable.Range(0, coins.Length), new ParallelOptions { MaxDegreeOfParallelism = 8 }, async (i, ct) =>
{
    Coin coin = coins[i];
    string[] months = [.. coin.Months()];
    string[] candles = await Task.WhenAll([
        .. months.Select(m => Fetch($"monthly/klines/{coin.Symbol}/1h", $"{coin.Symbol}-1h-{m}", $"{coin.Symbol}-1h-{m}", ct)),
        .. holes.Where(day => months.Contains(day[..7])).Select(day => Fetch($"daily/klines/{coin.Symbol}/1h", $"{coin.Symbol}-1h-{day}", $"{coin.Symbol}-1h-{day}", ct))]);
    string[] funding = await Task.WhenAll(months.Select(m => Fetch($"monthly/fundingRate/{coin.Symbol}", $"{coin.Symbol}-fundingRate-{m}", $"{coin.Symbol}-fundingRate-{m}", ct)));
    string[] index = coin.Symbol == IndexContract
        ? await Task.WhenAll([
            .. months.Select(m => Fetch($"monthly/indexPriceKlines/{coin.Symbol}/1h", $"{coin.Symbol}-1h-{m}", $"{coin.Symbol}-index-1h-{m}", ct)),
            .. indexHoles.Select(day => Fetch($"daily/indexPriceKlines/{coin.Symbol}/1h", $"{coin.Symbol}-1h-{day}", $"{coin.Symbol}-index-1h-{day}", ct))])
        : [];
    checksums[i] = Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\u0001', [.. candles, .. funding, .. index]))));
    if (!writeChecksums && checksums[i] != coin.Checksum)
    {
        rewritten.Add(coin.Symbol);
    }

    Interlocked.Add(ref noFunding, funding.Count(x => x.Length == 0));
    MarketKey perpetual = MarketKey.Parse($"bx-market:v2/BINANCE/{coin.Symbol}");
    await WriteCandles(perpetual, Rows(candles), traded: true, ct);

    // The archive stamps a payment up to a second after the hour it belongs to.
    await catalog.WriteFundingRatesAsync(Rows(funding).Select(x =>
    {
        UnixNanos paid = UnixNanos.FromMilliseconds(Milliseconds(x) / 60_000L * 60_000L);
        return new FundingRateUpdate(perpetual, Number(x[2]), null, paid, paid);
    }), ct);
    if (index.Length > 0)
    {
        await WriteCandles(MarketKey.Parse("bx-market:v2/INDEX/BTCDOM"), Rows(index), traded: false, ct);
    }

    Console.Write($"\r{Interlocked.Increment(ref done)}/{coins.Length} coins");
});
Console.WriteLine();

if (writeChecksums)
{
    File.WriteAllText($"{Entry}/data/symbols.csv", "symbol,months,sha256\n" + string.Concat(coins.Select((c, i) => $"{c.Symbol},{c.Spans},{checksums[i]}\n")));
}

if (!rewritten.IsEmpty)
{
    Console.WriteLine($"Binance has changed its data of {string.Join(", ", rewritten.Order(StringComparer.Ordinal))} since this entry was run, so your result may differ. audit.py compares the two.");
}

Console.WriteLine($"Catalog ready in {catalogPath}. Binance has no funding file for {noFunding} of the coin-months.");
return 0;

async Task WriteCandles(MarketKey key, List<string[]> rows, bool traded, CancellationToken ct)
{
    // Hours without a trade carry no price of their own. The index has no volume at all.
    if (traded)
    {
        rows.RemoveAll(x => Number(x[5]) == 0m);
    }

    byte pricePrecision = (byte)rows.Max(x => Enumerable.Range(1, 4).Max(k => Decimals(x[k])));
    byte sizePrecision = traded ? (byte)rows.Max(x => Decimals(x[5])) : (byte)0;
    await catalog.WriteInstrumentsAsync([Contract(key, pricePrecision, sizePrecision)], ct);
    CandleSeries hourly = CandleSeries.Parse($"bx-candle:v2/{key.Venue}/{key.Symbol}/hour/1/last/provider");
    await catalog.WriteBarsAsync(rows.Select(x =>
    {
        UnixNanos end = UnixNanos.FromMilliseconds(((Milliseconds(x) / HourMs) + 1) * HourMs);
        return new Bar(hourly, Price(x[1]), Price(x[2]), Price(x[3]), Price(x[4]), new Quantity(traded ? Number(x[5]) : 0m, sizePrecision), end, end);
    }), ct);

    Price Price(string text) => new(Number(text), pricePrecision);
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
async Task<string> Fetch(string folder, string name, string keepAs, CancellationToken ct)
{
    string path = $"{Work}/raw/{keepAs}.csv";
    if (File.Exists(path))
    {
        return await File.ReadAllTextAsync(path, ct);
    }

    string text = await Download($"{folder}/{name}", ct);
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

static long Milliseconds(string[] row) => long.Parse(row[0], CultureInfo.InvariantCulture);

static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

static int Decimals(string text) => (Number(text) / 1.000000000000000000000000000m).Scale;

static decimal Step(int decimals) => new(1, 0, 0, false, (byte)decimals);

/// <summary>One line of data/symbols.csv. Spans are the months in which the coin can be among the most traded, such as "2023-11:2024-08 2025-01:2025-02".</summary>
internal sealed record Coin(string Symbol, string Spans, string Checksum)
{
    public static Coin Parse(string line)
    {
        string[] parts = line.Split(',');
        return new Coin(parts[0], parts[1], parts[2]);
    }

    public IEnumerable<string> Months()
    {
        foreach (string span in Spans.Split(' '))
        {
            DateOnly[] ends = [.. span.Split(':').Select(x => DateOnly.ParseExact(x + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture))];
            for (DateOnly month = ends[0]; month <= ends[1]; month = month.AddMonths(1))
            {
                yield return month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            }
        }
    }
}
