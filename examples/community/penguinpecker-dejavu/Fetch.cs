#:project ../../../src/Bytex.Data/Bytex.Data.csproj
#:project Dejavu.csproj
#:property PublishAot=false

// Builds the catalog the backtest reads, from public endpoints only. No key is needed.
// Usage: dotnet run --file Fetch.cs -- <new-catalog-directory>
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text.RegularExpressions;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Penguinpecker.Dejavu;

if (args.Length != 1 || Path.Exists(args[0]))
{
    Console.Error.WriteLine("Give a directory that does not exist yet.");
    return 1;
}

const int CoinsPerMonth = 30;
const long Slot = Markets.SlotMilliseconds;
string[] routed = ["BTC", "ETH", "SOL", "XRP", "DOGE", "BNB", "AVAX", "LINK"];
long from = Ms(2022, 2, 3), to = Ms(2026, 12, 1);

using HttpClient http = new(new SocketsHttpHandler { EnableMultipleHttp2Connections = true, AutomaticDecompression = DecompressionMethods.All })
{
    DefaultRequestVersion = HttpVersion.Version20,
    Timeout = TimeSpan.FromSeconds(60),
};
const string Files = "https://data.binance.vision/data/";
string staging = args[0] + ".partial";
if (Directory.Exists(staging))
{
    Directory.Delete(staging, recursive: true);
}

MarketArchive archive = new(staging);
SortedDictionary<string, string> sums = new(StringComparer.Ordinal);
Exchanges exchanges = new(KeptAsync);

// Slow, because this exchange limits what it may be asked, so it runs beside the rest.
Task<Dictionary<string, List<(long Time, decimal Rate)>>> hyperliquidFunding = Task.Run(async () =>
{
    Dictionary<string, List<(long, decimal)>> all = [];
    foreach (string coin in routed)
    {
        all[coin] = await exchanges.FundingAsync(Markets.Perpetual("HYPERLIQUID", coin), Ms(2023, 5, 1), to + 60_000);
        Console.WriteLine($"Hyperliquid funding, {coin}: {all[coin].Count}");
    }

    return all;
});

// 1. Every USDT perpetual Binance has ever listed, dead ones included, as 8-hour bars.
string[] listed = [.. (await ListAsync("data/futures/um/monthly/klines/")).Select(p => p.Split('/')[^2]).Where(s => s.EndsWith("USDT", StringComparison.Ordinal)).Select(s => s[..^4]).Where(s => !Exchanges.NotCoins.Contains(s))];
Dictionary<string, SortedDictionary<long, Candle>> perps = [];
List<(string Coin, string Month)> monthly = [];
await Parallel.ForEachAsync(listed, new ParallelOptions { MaxDegreeOfParallelism = 32 }, async (coin, _) =>
{
    string prefix = $"data/futures/um/monthly/klines/{coin}USDT/8h/";
    foreach (string key in await ListAsync(prefix))
    {
        if (Regex.Match(key, @"8h-(\d{4}-\d\d)\.zip$") is { Success: true } m && string.CompareOrdinal(m.Groups[1].Value, "2021-12") >= 0)
        {
            lock (monthly)
            {
                monthly.Add((coin, m.Groups[1].Value));
            }
        }
    }
});
Console.WriteLine($"{listed.Length} perpetuals ever listed, {monthly.Count} monthly files");
await Parallel.ForEachAsync(monthly, new ParallelOptions { MaxDegreeOfParallelism = 200 }, async (file, _) =>
{
    List<Candle> rows = Klines(await ZipAsync($"{Files}futures/um/monthly/klines/{Uri.EscapeDataString(file.Coin)}USDT/8h/{Uri.EscapeDataString(file.Coin)}USDT-8h-{file.Month}.zip"));
    lock (perps)
    {
        SortedDictionary<long, Candle> all = perps.TryGetValue(file.Coin, out SortedDictionary<long, Candle>? known) ? known : perps[file.Coin] = [];
        foreach (Candle row in rows)
        {
            all[row.Time] = row;
        }
    }
});

// Some monthly files miss a few days that the daily files do have.
List<(string Coin, string Day)> holes = [];
foreach ((string coin, SortedDictionary<long, Candle> rows) in perps)
{
    long[] times = [.. rows.Keys];
    for (int i = 1; i < times.Length; i++)
    {
        long gap = times[i] - times[i - 1];
        if (gap > Slot && gap <= 30 * Slot)
        {
            holes.AddRange(Enumerable.Range(1, (int)(gap / Slot) - 1).Select(n => (coin, DateTimeOffset.FromUnixTimeMilliseconds(times[i - 1] + ((n - 1) * Slot)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));
        }
    }
}

int filled = 0;
await Parallel.ForEachAsync(holes.Distinct(), new ParallelOptions { MaxDegreeOfParallelism = 64 }, async (hole, _) =>
{
    List<Candle> rows = Klines(await ZipAsync($"{Files}futures/um/daily/klines/{Uri.EscapeDataString(hole.Coin)}USDT/8h/{Uri.EscapeDataString(hole.Coin)}USDT-8h-{hole.Day}.zip"));
    lock (perps)
    {
        filled += rows.Count(r => perps[hole.Coin].TryAdd(r.Time, r));
    }
});
Console.WriteLine($"{filled} bars missing from the monthly files were found in the daily ones");

// 2. On the 1st of each month, the 30 most traded coins of the 30 days before it. Nothing later is looked at.
SortedDictionary<string, string[]> members = [];
for (DateTime month = new(2022, 4, 1); month < new DateTime(2026, 12, 1); month = month.AddMonths(1))
{
    long first = new DateTimeOffset(month, TimeSpan.Zero).ToUnixTimeMilliseconds();
    List<(string Coin, decimal Volume)> ranked = [];
    foreach ((string coin, SortedDictionary<long, Candle> rows) in perps)
    {
        // A ticker that was silent for a month and came back is a different coin, so its age starts again.
        long born = 0, last = 0;
        foreach (long time in rows.Keys.TakeWhile(t => t <= first))
        {
            born = last == 0 || time - last > 90 * Slot ? time : born;
            last = time;
        }

        if (first - born >= 89 * Markets.DayMilliseconds && Exchanges.TypicalVolume(rows.Values, first) is { } volume)
        {
            ranked.Add((coin, volume));
        }
    }

    members[month.ToString("yyyy-MM", CultureInfo.InvariantCulture)] = Exchanges.Top(ranked, CoinsPerMonth);
}

string[] coins = [.. members.Values.SelectMany(m => m).Concat(routed).Distinct().Order(StringComparer.Ordinal)];
Console.WriteLine($"{coins.Length} coins were in a monthly top {CoinsPerMonth}; {coins.Count(c => perps[c].Keys.Last() < to - 9 * Slot)} of them have stopped trading");

// 3. Binance perpetual prices and funding, from two months before a coin is ranked to one month after.
int quotes = 0, rates = 0, readings = 0;
foreach (string coin in coins)
{
    HashSet<string> months = [.. members.Where(m => m.Value.Contains(coin) || routed.Contains(coin)).SelectMany(m => Enumerable.Range(-2, 4).Select(i => DateTime.ParseExact(m.Key, "yyyy-MM", CultureInfo.InvariantCulture).AddMonths(i).ToString("yyyy-MM", CultureInfo.InvariantCulture)))];
    MarketKey market = Markets.Perpetual(Markets.Hub, coin);
    await StoreAsync(market, coin, perps[coin].Values.Where(c => months.Contains(Month(c.Time - Slot))), perps[coin].Values, 0.0005m);
    List<(long, decimal)> funding = [];
    await Parallel.ForEachAsync(monthly.Where(f => f.Coin == coin && months.Contains(f.Month)), new ParallelOptions { MaxDegreeOfParallelism = 32 }, async (file, _) =>
    {
        string text = await ZipAsync($"{Files}futures/um/monthly/fundingRate/{Uri.EscapeDataString(coin)}USDT/{Uri.EscapeDataString(coin)}USDT-fundingRate-{file.Month}.zip");
        foreach (string[] c in Csv(text))
        {
            lock (funding)
            {
                funding.Add((long.Parse(c[0], CultureInfo.InvariantCulture), Number(c[2])));
            }
        }
    });
    await StoreFundingAsync(market, funding);
}

// 4. The crowd: how many accounts are long for each one short, over the last eight hours of the day before.
List<(string Coin, DateTime Day)> wanted = [];
foreach ((string month, string[] list) in members)
{
    for (DateTime day = DateTime.ParseExact(month, "yyyy-MM", CultureInfo.InvariantCulture); day.ToString("yyyy-MM", CultureInfo.InvariantCulture) == month; day = day.AddDays(1))
    {
        wanted.AddRange(list.Select(c => (c, day)));
    }
}

Dictionary<string, SortedDictionary<long, decimal>> crowd = coins.ToDictionary(c => c, _ => new SortedDictionary<long, decimal>());
await Parallel.ForEachAsync(wanted, new ParallelOptions { MaxDegreeOfParallelism = 200 }, async (w, _) =>
{
    string before = w.Day.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    string text = await ZipAsync($"{Files}futures/um/daily/metrics/{Uri.EscapeDataString(w.Coin)}USDT/{Uri.EscapeDataString(w.Coin)}USDT-metrics-{before}.zip");
    if (Markets.CrowdReading(Csv(text).Where(c => c[0].StartsWith(before, StringComparison.Ordinal) && string.CompareOrdinal(c[0][11..], "16:00") >= 0 && c[6].Length > 0).Select(c => Number(c[6]))) is { } ratio)
    {
        lock (crowd)
        {
            crowd[w.Coin][new DateTimeOffset(w.Day, TimeSpan.Zero).ToUnixTimeMilliseconds()] = ratio;
        }
    }
});
foreach (string coin in members.Values.SelectMany(m => m).Distinct().Order(StringComparer.Ordinal))
{
    await StoreReadingAsync(Markets.Crowd(coin), crowd[coin].Select(c => new Candle(c.Key, c.Value, c.Value, c.Value, 1m, 1m)));
}

// 5. The router's other markets: spot on Binance, perpetuals on three more exchanges, each at its own prices.
foreach (string coin in routed)
{
    List<Candle> spot = [];
    foreach (string month in monthly.Where(f => f.Coin == "BTC").Select(f => f.Month).Distinct().Order(StringComparer.Ordinal))
    {
        spot.AddRange(Klines(await ZipAsync($"{Files}spot/monthly/klines/{coin}USDT/8h/{coin}USDT-8h-{month}.zip")));
    }

    await StoreAsync(Markets.Spot(coin), coin, spot, [], 0.001m);
    foreach ((string venue, decimal fee) in new[] { ("BYBIT", 0.00055m), ("KUCOIN", 0.0006m), ("HYPERLIQUID", 0.00045m) })
    {
        MarketKey market = Markets.Perpetual(venue, coin);
        List<Candle> prices = await exchanges.ClosesAsync(market, from - (60 * Slot), to);
        await StoreAsync(market, coin, prices, [], fee);
        await StoreFundingAsync(market, venue == "HYPERLIQUID" ? (await hyperliquidFunding)[coin] : await exchanges.FundingAsync(market, from - (60 * Slot), to));
        Console.WriteLine($"{market}: {prices.Count} prices");
    }
}

// 6. The options market's own forecast of Bitcoin's swings: Deribit's DVOL index at midnight.
await StoreReadingAsync(Markets.Dvol, (await exchanges.DvolAsync(from - (6 * Slot), to)).Where(v => v.Time >= from).Select(v => new Candle(v.Time, v.Value, v.Value, v.Value, 1m, 1m)));
Directory.Move(staging, args[0]);
Console.WriteLine($"Total: {quotes} quotes, {rates} funding rates, {readings} readings");
Console.WriteLine($"sha256 {Hash(string.Join('\n', sums.Select(s => s.Key + " " + s.Value)))}");
return 0;

// The catalog's files are named at random, so the checksum of a download is taken over the values themselves.
void Sum(string what, IEnumerable<string> values) => sums[what] = Hash(string.Join('\n', values));

static string Hash(string text) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

// A quote for each 8-hour close. Half the spread is 1% of the coin's usual 8-hour range and at least 0.01%, so a wild coin
// costs more to trade; the size on offer is 1% of what traded in those eight hours. Both use only bars already closed.
async Task StoreAsync(MarketKey market, string coin, IEnumerable<Candle> candles, IEnumerable<Candle> history, decimal fee)
{
    List<Candle> kept = [.. candles.Where(c => c.Time >= from && c.Time <= to).OrderBy(c => c.Time)];
    Instrument instrument = Describe(market, coin, kept, fee);
    List<QuoteTick> ticks = [];
    Queue<decimal> ranges = new(history.Where(c => kept.Count > 0 && c.Time < kept[0].Time).TakeLast(90).Select(Range));
    foreach (Candle candle in kept)
    {
        ranges.Enqueue(Range(candle));
        if (ranges.Count > 90)
        {
            ranges.Dequeue();
        }

        decimal half = candle.Close * Math.Max(0.0001m, 0.01m * ranges.Average());
        Quantity size = instrument.MakeQuantity(Math.Max(candle.Volume * 0.01m, instrument.SizeIncrement.Value));
        UnixNanos time = UnixNanos.FromMilliseconds(candle.Time);
        ticks.Add(new QuoteTick(market, instrument.MakePrice(candle.Close - half), instrument.MakePrice(candle.Close + half), size, size, time, time));
    }

    await archive.WriteInstrumentsAsync([instrument]);
    await archive.WriteQuoteTicksAsync(ticks);
    Sum($"quotes {market}", ticks.Select(t => string.Create(CultureInfo.InvariantCulture, $"{t.EventTime.Value} {t.Bid.Value} {t.Ask.Value} {t.BidSize.Value} {fee}")));
    quotes += ticks.Count;
    await StoreReadingAsync(Markets.Closes(market), kept);
}

async Task StoreFundingAsync(MarketKey market, IEnumerable<(long Time, decimal Rate)> funding)
{
    FundingRateUpdate[] updates = [.. funding.Where(f => f.Time >= from && f.Time <= to + 60_000).DistinctBy(f => f.Time).OrderBy(f => f.Time)
        .Select(f => new FundingRateUpdate(market, f.Rate, null, UnixNanos.FromMilliseconds(f.Time), UnixNanos.FromMilliseconds(f.Time)))];
    if (updates.Length > 0)
    {
        await archive.WriteFundingRatesAsync(updates);
    }

    Sum($"funding {market}", updates.Select(u => string.Create(CultureInfo.InvariantCulture, $"{u.EventTime.Value} {u.Rate}")));
    rates += updates.Length;
}

// Closed prices, the account ratio and DVOL travel as candles on venues nobody trades on, so the engine hands them over in time order.
async Task StoreReadingAsync(MarketKey reading, IEnumerable<Candle> candles)
{
    Bar[] bars = [.. candles.OrderBy(c => c.Time).Select(c => Markets.Bar(reading, c.Time, c.High, c.Low, c.Close, c.Volume))];
    await archive.WriteInstrumentsAsync([Markets.Reading(reading)]);
    await archive.WriteBarsAsync(bars);
    Sum($"readings {reading}", bars.Select(b => string.Create(CultureInfo.InvariantCulture, $"{b.EventTime.Value} {b.High.Value} {b.Low.Value} {b.Close.Value} {b.Volume.Value}")));
    readings += bars.Length;
}

// The exchange no longer describes dead contracts, so steps are derived: six significant digits of price, lots worth about a dollar.
Instrument Describe(MarketKey market, string coin, List<Candle> candles, decimal fee)
{
    byte price = (byte)Math.Clamp(6 - (int)Math.Ceiling(Math.Log10((double)candles.Min(c => c.Close))), 2, 12);
    byte lot = (byte)Math.Clamp((int)Math.Ceiling(Math.Log10((double)candles.Max(c => c.Close))), 0, 6);
    bool perpetual = Markets.IsPerpetual(market);
    InstrumentSpec spec = new()
    {
        Id = market,
        RawSymbol = market.Symbol,
        AssetClass = AssetClass.Crypto,
        InstrumentClass = perpetual ? InstrumentClass.Swap : InstrumentClass.Spot,
        BaseCurrency = Currency.FromCode(coin),
        QuoteCurrency = Currencies.USDT,
        SettlementCurrency = Currencies.USDT,
        PricePrecision = price,
        PriceIncrement = new Price(new decimal(1, 0, 0, false, price), price),
        SizePrecision = lot,
        SizeIncrement = new Quantity(new decimal(1, 0, 0, false, lot), lot),
        MinQuantity = new Quantity(new decimal(1, 0, 0, false, lot), lot),
        MarginInit = perpetual ? 0.02m : 1m, // coins are paid for in full
        MarginMaint = perpetual ? 0.01m : 0m,
        MakerFee = fee,
        TakerFee = fee,
        EventTime = UnixNanos.FromMilliseconds(from),
        CreatedTime = UnixNanos.FromMilliseconds(from),
    };
    return perpetual ? new CryptoPerpetual(spec) : new CurrencyPair(spec);
}

// The exchanges' own interfaces are slow to ask, so their answers are kept beside the catalog and a second try resumes.
async Task<string> KeptAsync(string url, string? body)
{
    string path = Path.Combine(args[0] + ".answers", Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(body ?? url))) + ".json");
    if (!File.Exists(path))
    {
        string answer = await RetryAsync(async () =>
        {
            if (body is null)
            {
                string text = await http.GetStringAsync(url);
                return Exchanges.Refuses(text) ? throw new HttpRequestException(text[..Math.Min(200, text.Length)]) : text;
            }

            await Task.Delay(1000);
            using HttpResponseMessage response = await http.PostAsync(url, new StringContent(body, System.Text.Encoding.UTF8, "application/json"));
            return await response.EnsureSuccessStatusCode().Content.ReadAsStringAsync();
        }) ?? throw new InvalidOperationException("Not found: " + (body ?? url));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, answer);
    }

    return await File.ReadAllTextAsync(path);
}

// The text of the only file in an archive, or nothing where the venue never published one.
async Task<string> ZipAsync(string url)
{
    byte[]? bytes = await RetryAsync(() => http.GetByteArrayAsync(url));
    if (bytes is null)
    {
        return "";
    }

    using ZipArchive zip = new(new MemoryStream(bytes));
    using StreamReader reader = new(zip.Entries[0].Open());
    return await reader.ReadToEndAsync();
}

static async Task<T?> RetryAsync<T>(Func<Task<T>> get)
    where T : class
{
    for (int attempt = 1; ; attempt++)
    {
        try
        {
            return await get();
        }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException && attempt < 12)
        {
            await Task.Delay(1500 * attempt);
        }
    }
}

async Task<List<string>> ListAsync(string prefix)
{
    List<string> keys = [];
    for (string marker = ""; ;)
    {
        string page = await RetryAsync(() => http.GetStringAsync($"https://s3-ap-northeast-1.amazonaws.com/data.binance.vision?delimiter=/&prefix={Uri.EscapeDataString(prefix)}&marker={Uri.EscapeDataString(marker)}")) ?? "";
        List<string> found = [.. Regex.Matches(page, "<CommonPrefixes><Prefix>([^<]+)|<Key>([^<]+)").Select(m => m.Groups[1].Length > 0 ? m.Groups[1].Value : m.Groups[2].Value)];
        keys.AddRange(found);
        if (!page.Contains("<IsTruncated>true", StringComparison.Ordinal) || found.Count == 0)
        {
            return keys;
        }

        marker = Regex.Match(page, "<NextMarker>([^<]+)") is { Success: true } next ? next.Groups[1].Value : found[^1];
    }
}

// After a delisting the venue goes on publishing flat bars with no volume; those are not prices.
static List<Candle> Klines(string text) => [.. Csv(text).Select(c =>
{
    long open = long.Parse(c[0], CultureInfo.InvariantCulture);
    return new Candle((open > 100_000_000_000_000 ? open / 1000 : open) + Slot, Number(c[2]), Number(c[3]), Number(c[4]), Number(c[5]), Number(c[7]));
}).Where(r => r.Turnover > 0m)];

static IEnumerable<string[]> Csv(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => char.IsAsciiDigit(l[0])).Select(l => l.TrimEnd('\r').Replace("\"", "", StringComparison.Ordinal).Split(','));

static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

static decimal Range(Candle candle) => candle.Close == 0m ? 0m : (candle.High - candle.Low) / candle.Close;

static string Month(long time) => DateTimeOffset.FromUnixTimeMilliseconds(time).ToString("yyyy-MM", CultureInfo.InvariantCulture);

static long Ms(int year, int month, int day) => new DateTimeOffset(year, month, day, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
