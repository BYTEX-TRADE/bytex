#:project ../../../src/Bytex.Data/Bytex.Data.csproj
#:property PublishAot=false

using System.Globalization;
using System.Security.Cryptography;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

var source = args[0];
var destination = args[1];
if (Path.Exists(destination))
{
    throw new IOException("Choose a new catalog directory.");
}
var fees = decimal.Parse(args[2], CultureInfo.InvariantCulture) / 10000m;
var archive = new MarketArchive(destination);
foreach (string asset in new[] { "BTC", "ETH", "LTC", "XRP" })
{
    string pair = asset + "USDT";
    string file = Path.Combine(source, pair + ".csv");
    string hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
    if (!File.ReadAllLines(Path.Combine(Path.GetDirectoryName(source)!, "sha256.txt"))
        .Contains($"{pair} 2526 {hash}"))
    {
        throw new InvalidDataException(pair);
    }

    var key = MarketKey.Parse("bx-market:v2/BINANCE/" + pair);
    var step = asset switch
    {
        "ETH" => new Quantity(0.0001m, 4),
        "LTC" => new Quantity(0.001m, 3),
        "BTC" => new Quantity(0.00001m, 5),
        _ => new Quantity(0.1m, 1),
    };
    var tick = asset switch
    {
        "BTC" or "ETH" or "LTC" => new Price(0.01m, 2),
        _ => new Price(0.00001m, 5),
    };
    var instrument = new CurrencyPair(new InstrumentSpec
    {
        Id = key, RawSymbol = new Symbol(pair),
        AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
        BaseCurrency = Currency.FromCode(asset), QuoteCurrency = Currencies.USDT,
        PricePrecision = tick.Precision, PriceIncrement = tick,
        SizePrecision = step.Precision, SizeIncrement = step, MinQuantity = step,
        MinNotional = new Money(5m, Currencies.USDT), MakerFee = fees, TakerFee = fees,
    });
    await archive.WriteInstrumentsAsync([instrument]);
    var series = new CandleSeries(key, new SamplingRule(1, SamplingMethod.Day, PriceType.Last));
    var bars = new List<Bar>();
    var date = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
    foreach (string line in File.ReadLines(file))
    {
        string[] fields = line.Split(',');
        if (fields[0] != date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
        {
            throw new InvalidDataException(fields[0]);
        }
        date = date.AddDays(1);
        var ts = UnixNanos.FromDateTimeOffset(date);
        decimal Number(int i) => decimal.Parse(fields[i], CultureInfo.InvariantCulture);
        Price Px(int i) => new(Number(i), 8);
        bars.Add(new Bar(series, Px(1), Px(2), Px(3), Px(4), new Quantity(Number(5), 8), ts, ts));
    }
    await archive.WriteBarsAsync(bars);
    Console.WriteLine($"{pair}: {bars.Count} daily bars, SHA-256 {hash}");
}

string hourFile = Path.Combine(source, "hours.csv");
string hourHash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(hourFile)));
if (hourHash != File.ReadAllText(Path.Combine(Path.GetDirectoryName(source)!, "hourly.sha256")).Trim())
{
    throw new InvalidDataException("Hourly BTC checksum mismatch.");
}
var hourly = new CandleSeries(MarketKey.Parse("bx-market:v2/BINANCE/BTCUSDT"),
    new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
var hours = new List<Bar>();
foreach (string line in File.ReadLines(hourFile))
{
    string[] fields = line.Split(',');
    decimal Number(int i) => decimal.Parse(fields[i], CultureInfo.InvariantCulture);
    Price Px(int i) => new(Number(i), 8);
    var ts = UnixNanos.FromMilliseconds(long.Parse(fields[0], CultureInfo.InvariantCulture) + 3_600_000L);
    hours.Add(new Bar(hourly, Px(1), Px(2), Px(3), Px(4), new Quantity(Number(5), 8), ts, ts));
}
await archive.WriteBarsAsync(hours);
Console.WriteLine($"BTCUSDT: {hours.Count} hourly bars, SHA-256 {hourHash}");
