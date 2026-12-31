#:project ../../../src/Bytex.Data/Bytex.Data.csproj
#:project Umbrella.csproj
#:property PublishAot=false

// Builds the catalog the backtest reads, from public endpoints of OKX and Deribit only. No key is needed.
// Usage: dotnet run --file Fetch.cs -- <new-catalog-directory>
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using EnragedPanda69.Umbrella;

if (args.Length != 1 || Path.Exists(args[0]))
{
    Console.Error.WriteLine("Give a directory that does not exist yet.");
    return 1;
}

const long Minute = 60_000, Hour = 60 * Minute, Slot = 8 * Hour;
const double Year = 365.0 * 24 * Hour;
const double HalfSpread = 1.5; // volatility points either side of the fitted line
const decimal MarketHalfSpread = 0.0002m; // of the coin and its perpetual
string[] coins = ["BTC", "ETH"];
DateTimeOffset[] rolls = [.. Enumerable.Range(0, 47).Select(new DateTimeOffset(2023, 2, 1, 0, 0, 0, TimeSpan.Zero).AddMonths)];
long from = rolls[0].ToUnixTimeMilliseconds(), to = rolls[^1].ToUnixTimeMilliseconds();

using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };
string answers = args[0] + ".answers", staging = args[0] + ".partial";
Directory.CreateDirectory(answers);
if (Directory.Exists(staging))
{
    Directory.Delete(staging, recursive: true);
}

MarketArchive archive = new(staging);
SortedDictionary<string, string> sums = new(StringComparer.Ordinal);
int quotes = 0, rates = 0, contracts = 0, thin = 0, fewest = int.MaxValue;
foreach (string coin in coins)
{
    // 1. One-minute candles. What is kept is the price at every 8-hour close, and that of every minute an option trade may need.
    Dictionary<long, double> minutes = [];
    SortedDictionary<long, decimal> spot = await ClosesAsync($"instType=SPOT&instIdList={coin}-USDT", minutes);
    SortedDictionary<long, decimal> perpetual = await ClosesAsync($"instType=SWAP&instFamilyList={coin}-USDT", null);
    await StoreMarketAsync(Okx.Market(coin, perpetual: false), spot);
    await StoreMarketAsync(Okx.Market(coin, perpetual: true), perpetual);

    // 2. Funding that was paid.
    List<FundingRateUpdate> funding = [];
    await foreach (string[] row in RowsAsync($"module=3&instType=SWAP&instFamilyList={coin}-USDT&dateAggrType=monthly", rolls[0], rolls[^2], 46, "funding_time", "funding_rate"))
    {
        long time = long.Parse(row[0], CultureInfo.InvariantCulture);
        if (time >= from && time <= to)
        {
            funding.Add(new FundingRateUpdate(Okx.Perpetual(coin), Number(row[1]), null, UnixNanos.FromMilliseconds(time), UnixNanos.FromMilliseconds(time)));
        }
    }

    await archive.WriteFundingRatesAsync(funding);
    rates += funding.Count;
    Sum($"funding {coin}", funding.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.EventTime.Value} {f.Rate}")));

    // 3. Deribit's DVOL, hourly: the volatility that option prices there expect.
    Dictionary<long, double> dvol = [];
    for (long at = from - Hour; at < to; at += 1000 * Hour)
    {
        using JsonDocument page = JsonDocument.Parse(await KeptAsync($"https://www.deribit.com/api/v2/public/get_volatility_index_data?currency={coin}&start_timestamp={at}&end_timestamp={Math.Min(to, at + (999 * Hour))}&resolution=3600"));
        foreach (JsonElement candle in page.RootElement.GetProperty("result").GetProperty("data").EnumerateArray())
        {
            dvol[candle[0].GetInt64() + Hour] = candle[4].GetDouble();
        }
    }

    // 4. For every roll day a line through the put trades of the 48 hours before it, and the contracts that changed hands then.
    List<(double Level, double Slope)> boards = [];
    List<(decimal Strike, decimal Coins)[]> listed = [];
    foreach (DateTimeOffset roll in rolls)
    {
        long now = roll.ToUnixTimeMilliseconds(), expiry = Okx.Expiry(roll).ToUnixTimeMilliseconds();
        List<(double X, double Volatility, double Weight)> points = [];
        SortedDictionary<decimal, decimal> traded = [];
        await foreach (string[] row in RowsAsync($"module=1&instType=OPTION&instFamilyList={coin}-USD&dateAggrType=daily", roll.AddDays(-2), roll, 3, "instrument_name", "price", "size", "created_time"))
        {
            long time = long.Parse(row[3], CultureInfo.InvariantCulture);
            if (time < now - (48 * Hour) || time >= now)
            {
                continue;
            }

            // Such as BTC-USD-230331-21000-P. Prices are in the coin, sizes in contracts of 0.01 BTC or 0.1 ETH.
            string[] name = row[0].Split('-');
            long ends = DateTimeOffset.ParseExact(name[2], "yyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUnixTimeMilliseconds() + Slot;
            decimal strike = Number(name[3]), size = Number(row[2]);
            if (ends == expiry && strike >= 0.80m * spot[now] && strike <= spot[now])
            {
                traded[strike] = traded.GetValueOrDefault(strike) + (name[4] == "P" ? size * (coin == "BTC" ? 0.01m : 0.1m) : 0m);
            }

            double price = minutes[time - (time % Minute)], moneyness = (double)strike / price, years = (ends - time) / Year;
            if (name[4] == "P" && years * 365 is >= 20 and <= 100 && moneyness is >= 0.65 and <= 1.05
                && OptionMath.Volatility(price, (double)strike, years, (double)Number(row[1]) * price) is { } volatility)
            {
                points.Add((Math.Log(moneyness) / Math.Sqrt(years), volatility, (double)Math.Min(size, 10m)));
            }
        }

        if (points.Count < 15 || traded.Count == 0)
        {
            throw new InvalidOperationException($"Too few option trades on {coin} before {roll:yyyy-MM-dd} to know a price.");
        }

        fewest = Math.Min(fewest, points.Count);
        boards.Add(OptionMath.Line(points));
        listed.Add([.. traded.Select(t => (t.Key, t.Value))]);
    }

    // 5. Quotes of each contract from the roll day that may buy it to the next one, which sells it. In between nobody can trade on
    // them: a mark has no size.
    for (int i = 0; i < rolls.Length - 1; i++)
    {
        long bought = rolls[i].ToUnixTimeMilliseconds(), sold = rolls[i + 1].ToUnixTimeMilliseconds();
        DateTimeOffset expiry = Okx.Expiry(rolls[i]);
        foreach ((decimal strike, _) in listed[i])
        {
            OptionContract put = Okx.Put(coin, expiry, strike, rolls[i]);
            List<QuoteTick> ticks = [];
            for (long time = bought; time <= sold; time += Slot)
            {
                bool tradable = time == bought || time == sold;
                (double level, double slope) = time == sold ? boards[i + 1] : boards[i];
                double price = (double)spot[time], years = (expiry.ToUnixTimeMilliseconds() - time) / Year;
                double middle = level + (time == sold ? 0 : dvol[time] - dvol[bought]) + (slope * Math.Log((double)strike / price) / Math.Sqrt(years));
                ticks.Add(Quote(put,
                    (decimal)OptionMath.PutPrice(price, (double)strike, years, middle - (tradable ? HalfSpread : 0)),
                    (decimal)OptionMath.PutPrice(price, (double)strike, years, middle + (tradable ? HalfSpread : 0)),
                    time, tradable));
            }

            await StoreAsync(put, ticks);
            contracts++;
        }

        // How much of the put the submitted settings buy really changed hands: a quarter of 100,000 USDT is insured per coin.
        thin += listed[i].MinBy(l => Math.Abs(l.Strike - (0.90m * spot[bought]))).Coins * spot[bought] < 25_000m ? 1 : 0;
    }

    Console.WriteLine($"{coin} is done");
}

Directory.Move(staging, args[0]);
Console.WriteLine($"Every roll day had at least {fewest} put trades to fit. In {thin} of {coins.Length * (rolls.Length - 1)} cases less than 25,000 USDT of the put nearest to 90% had changed hands");
Console.WriteLine($"Total: {contracts} puts, {quotes} quotes, {rates} funding rates");
Console.WriteLine($"sha256 {Hash(string.Join('\n', sums.Select(s => $"{s.Key} {s.Value}")))}");
return 0;

async Task<SortedDictionary<long, decimal>> ClosesAsync(string market, Dictionary<long, double>? minutes)
{
    SortedDictionary<long, decimal> closes = [];
    foreach ((string period, DateTimeOffset begin, DateTimeOffset end, int files) in new[] { ("monthly", rolls[0].AddMonths(-1), rolls[^2], 47), ("daily", rolls[^1], rolls[^1], 1) })
    {
        await foreach (string[] row in RowsAsync($"module=2&{market}&dateAggrType={period}", begin, end, files, "open_time", "open", "close"))
        {
            long time = long.Parse(row[0], CultureInfo.InvariantCulture);
            if ((time + Minute) % Slot == 0 && time + Minute >= from && time + Minute <= to)
            {
                closes[time + Minute] = decimal.Round(Number(row[2]), 2);
            }

            DateTimeOffset next = DateTimeOffset.FromUnixTimeMilliseconds(time).AddDays(2);
            if (minutes is not null && next.Day <= 2)
            {
                minutes[time] = (double)decimal.Round(Number(row[1]), 2);
            }
        }
    }

    for (long time = from; time <= to; time += Slot)
    {
        if (!closes.ContainsKey(time))
        {
            throw new InvalidOperationException($"No price of {market} at {DateTimeOffset.FromUnixTimeMilliseconds(time):u}.");
        }
    }

    return closes;
}

Task StoreMarketAsync(Instrument market, SortedDictionary<long, decimal> closes) =>
    StoreAsync(market, [.. closes.Select(c => Quote(market, c.Value * (1m - MarketHalfSpread), c.Value * (1m + MarketHalfSpread), c.Key, tradable: true))]);

QuoteTick Quote(Instrument market, decimal bid, decimal ask, long time, bool tradable)
{
    Quantity size = market.MakeQuantity(tradable ? 1000m : 0m);
    return new QuoteTick(market.Id, market.MakePrice(bid), market.MakePrice(ask), size, size, UnixNanos.FromMilliseconds(time), UnixNanos.FromMilliseconds(time));
}

async Task StoreAsync(Instrument market, List<QuoteTick> ticks)
{
    await archive.WriteInstrumentsAsync([market]);
    await archive.WriteQuoteTicksAsync(ticks);
    quotes += ticks.Count;
    Sum(string.Create(CultureInfo.InvariantCulture, $"quotes {market.Id} {market.TakerFee} {market.MarginInit} {market.MarginMaint}"), ticks.Select(t => string.Create(CultureInfo.InvariantCulture, $"{t.EventTime.Value} {t.Bid.Value} {t.Ask.Value} {t.AskSize.Value}")));
}

// ----- Asking -----

// The named columns of every file OKX lists for a period. A monthly file is cut at 16:00 UTC, midnight in Hong Kong, and so is a daily one.
async IAsyncEnumerable<string[]> RowsAsync(string query, DateTimeOffset begin, DateTimeOffset end, int expected, params string[] columns)
{
    SortedDictionary<string, string> files = new(StringComparer.Ordinal);
    for (DateTimeOffset at = begin; at <= end; at = at.AddMonths(9))
    {
        DateTimeOffset until = at.AddMonths(8) < end ? at.AddMonths(8) : end;
        string url = $"https://www.okx.com/api/v5/public/market-data-history?{query}&begin={at.ToUnixTimeMilliseconds()}&end={until.ToUnixTimeMilliseconds()}";
        using JsonDocument list = JsonDocument.Parse(await KeptAsync(url));
        JsonElement[] found = [.. list.RootElement.GetProperty("data").EnumerateArray().SelectMany(d => d.GetProperty("details").EnumerateArray()).SelectMany(d => d.GetProperty("groupDetails").EnumerateArray())];
        foreach (JsonElement file in found)
        {
            files[file.GetProperty("filename").GetString()!] = file.GetProperty("url").GetString()!;
        }

        if (found.Length == 0)
        {
            File.Delete(PathOf(url));
        }
    }

    if (files.Count != expected)
    {
        throw new InvalidOperationException($"OKX lists {files.Count} files instead of {expected} for {query} from {begin:yyyy-MM-dd} to {end:yyyy-MM-dd}.");
    }

    foreach (string url in files.Values)
    {
        using ZipArchive zip = new(new MemoryStream(await KeptAsync(url)));
        using StreamReader reader = new(zip.Entries[0].Open());
        string[] header = (await reader.ReadLineAsync())!.Split(',');
        int[] wanted = [.. columns.Select(c => Array.IndexOf(header, c))];
        while (await reader.ReadLineAsync() is { } line)
        {
            string[] cells = line.Split(',');
            yield return [.. wanted.Select(i => cells[i])];
        }
    }
}

// One question at a time, half a second apart. Every answer is kept beside the catalog, so a second try goes on where the first stopped.
async Task<byte[]> KeptAsync(string url)
{
    string path = PathOf(url);
    for (int attempt = 1; !File.Exists(path); attempt++)
    {
        await Task.Delay(500 * attempt);
        try
        {
            byte[] answer = await http.GetByteArrayAsync(url);
            await File.WriteAllBytesAsync(path + ".part", answer);
            File.Move(path + ".part", path, overwrite: true);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException && attempt < 8)
        {
            Console.WriteLine($"Asking again: {e.Message}");
        }
    }

    return await File.ReadAllBytesAsync(path);
}

string PathOf(string url) => Path.Combine(answers, Hash(url));

void Sum(string name, IEnumerable<string> lines) => sums[name] = Hash(string.Join('\n', lines));

static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

static decimal Number(string text) => decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
