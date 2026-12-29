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

// Fills a Bytex catalog with Binance's public BTCUSDT perpetual archive: eight-hour bars and settled funding rates.
// Every file is checked against the SHA-256 Binance publishes beside it. No account or key is needed.
const string Archive = "data/futures/um/monthly/";
string[] hosts = ["https://data.binance.vision/", "https://s3-ap-northeast-1.amazonaws.com/data.binance.vision/"];
string path = args.Length > 0 ? args[0] : "./catalog-covers-the-rent";
if (Directory.Exists(path))
{
    Console.Error.WriteLine($"{path} already exists. Choose another directory, or remove it to load again.");
    return 1;
}

List<string> months = [];
for (DateOnly m = new(2021, 1, 1); m <= new DateOnly(2026, 11, 1); m = m.AddMonths(1))
{
    months.Add(m.ToString("yyyy-MM", CultureInfo.InvariantCulture));
}

using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };
string[][] barRows = await FetchAsync(m => $"klines/BTCUSDT/8h/BTCUSDT-8h-{m}.zip");
string[][] fundingRows = await FetchAsync(m => $"fundingRate/BTCUSDT/BTCUSDT-fundingRate-{m}.zip");

MarketKey key = MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT-PERP");
CandleSeries series = CandleSeries.Parse("bx-candle:v2/BINANCE/BTCUSDT-PERP/hour/8/last/provider");
CryptoPerpetual perpetual = new(new InstrumentSpec
{
    Id = key,
    AssetClass = AssetClass.Crypto,
    InstrumentClass = InstrumentClass.Swap,
    QuoteCurrency = Currencies.USDT,
    BaseCurrency = Currencies.BTC,
    SettlementCurrency = Currencies.USDT,
    PricePrecision = 2,
    SizePrecision = 3,
    PriceIncrement = new Price(0.01m, 2),
    SizeIncrement = new Quantity(0.001m, 3),
    MinQuantity = new Quantity(0.001m, 3),
    MarginInit = 0.05m,
    MarginMaint = 0.025m,
    MakerFee = 0.0002m,
    TakerFee = 0.0005m,
});

// A bar is stamped when it closes, so nothing can read it before it was complete.
List<Bar> bars = [.. barRows.Select(r =>
{
    UnixNanos close = At(long.Parse(r[0], CultureInfo.InvariantCulture) + 28_800_000L);
    return new Bar(series, perpetual.MakePrice(D(r[1])), perpetual.MakePrice(D(r[2])), perpetual.MakePrice(D(r[3])),
        perpetual.MakePrice(D(r[4])), perpetual.MakeQuantity(D(r[5])), close, close);
})];

// The archive stamps a payment between 0 and some milliseconds past the hour. One second is added so a bar closing on the
// hour never sees, in any order of events, a rate that was still being settled. The next payment is due on the hour.
List<FundingRateUpdate> funding = [.. fundingRows.Select(r =>
{
    long paid = long.Parse(r[0], CultureInfo.InvariantCulture);
    long hour = (long)Math.Round(paid / 3_600_000m);
    return new FundingRateUpdate(key, D(r[2]), At((hour + long.Parse(r[1], CultureInfo.InvariantCulture)) * 3_600_000L), At(paid + 1_000L), At(paid + 1_000L));
})];

MarketArchive catalog = new(path);
await catalog.WriteInstrumentsAsync([perpetual]);
await catalog.WriteBarsAsync(bars);
await catalog.WriteFundingRatesAsync(funding);

using IncrementalHash digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
foreach (string[] row in barRows.Select(r => r[..6]).Concat(fundingRows))
{
    digest.AppendData(Encoding.ASCII.GetBytes(string.Join(',', row) + "\n"));
}

Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{bars.Count} bars and {funding.Count} funding payments written to {path}"));
Console.WriteLine("Input digest " + Convert.ToHexStringLower(digest.GetHashAndReset()));
return 0;

static decimal D(string s) => decimal.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

static UnixNanos At(long milliseconds) => new(milliseconds * 1_000_000L);

async Task<string[][]> FetchAsync(Func<string, string> name)
{
    using SemaphoreSlim gate = new(8);
    string[][][] files = await Task.WhenAll(months.Select(async m =>
    {
        await gate.WaitAsync();
        try
        {
            return await FileAsync(Archive + name(m));
        }
        finally
        {
            gate.Release();
        }
    }));
    return [.. files.SelectMany(f => f)];
}

async Task<string[][]> FileAsync(string file)
{
    Exception? last = null;
    foreach (string host in Enumerable.Repeat(hosts, 3).SelectMany(h => h))
    {
        try
        {
            byte[] zip = await http.GetByteArrayAsync(host + file);
            string expected = (await http.GetStringAsync(host + file + ".CHECKSUM")).Split(' ')[0];
            string actual = Convert.ToHexStringLower(SHA256.HashData(zip));
            if (actual != expected)
            {
                throw new InvalidDataException($"{file} does not match its published checksum.");
            }

            using ZipArchive archive = new(new MemoryStream(zip));
            using StreamReader reader = new(archive.Entries[0].Open());
            string text = await reader.ReadToEndAsync();
            return [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(l => char.IsAsciiDigit(l[0])).Select(l => l.Split(','))];
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            last = e;
        }
    }

    throw new InvalidOperationException($"Could not download {file} from either Binance archive address.", last);
}
