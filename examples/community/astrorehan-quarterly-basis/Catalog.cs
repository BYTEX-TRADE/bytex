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
    throw new IOException("A fresh output directory is required.");
}
var rate = decimal.Parse(args[2], CultureInfo.InvariantCulture) / 10000m;
var archive = new MarketArchive(destination);
var instruments = new List<Instrument>();
var manifest = File.ReadAllLines(Path.Combine(Path.GetDirectoryName(source)!, "hashes.txt"));
foreach (string line in manifest)
{
    var fields = line.Split(' ');
    string symbol = fields[0];
    string file = Path.Combine(source, symbol + ".csv");
    if (Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))) != fields[2])
    {
        throw new InvalidDataException(symbol);
    }
    bool dated = symbol.Contains('_');
    var asset = symbol.StartsWith("BTC", StringComparison.Ordinal) ? Currencies.BTC : Currencies.ETH;
    string venue = dated ? "DATED" : "SPOT";
    MarketKey key = MarketKey.Parse($"bx-market:v2/{venue}/{symbol}");
    var tick = dated && asset == Currencies.BTC ? new Price(0.1m, 1) : new Price(0.01m, 2);
    var spec = new InstrumentSpec
    {
        Id = key, RawSymbol = new Symbol(symbol), AssetClass = AssetClass.Crypto,
        InstrumentClass = dated ? InstrumentClass.Future : InstrumentClass.Spot,
        BaseCurrency = asset, QuoteCurrency = Currencies.USDT,
        PricePrecision = tick.Precision, PriceIncrement = tick,
        SizePrecision = 3, SizeIncrement = new Quantity(0.001m, 3),
        MinQuantity = new Quantity(0.001m, 3), MinNotional = new Money(5m, Currencies.USDT),
        MarginInit = dated ? 1m : 0m, MarginMaint = dated ? 0.05m : 0m,
        MakerFee = rate, TakerFee = rate,
    };
    var series = new CandleSeries(key, new SamplingRule(1, SamplingMethod.Day, PriceType.Last));
    var bars = new List<Bar>();
    foreach (string csv in File.ReadLines(file))
    {
        string[] r = csv.Split(',');
        var t = UnixNanos.Parse(r[0] + "T00:00:00Z");
        if (bars.Count > 0 && t != bars[^1].EventTime.AddNanos(UnixNanos.NanosPerDay))
        {
            throw new InvalidDataException(csv);
        }
        decimal Number(int i) => decimal.Parse(r[i], CultureInfo.InvariantCulture);
        Price Px(int i) => new(Number(i), tick.Precision);
        bars.Add(new Bar(series, Px(1), Px(2), Px(3), Px(4), new Quantity(Number(5), 8), t, t));
    }
    if (bars.Count != int.Parse(fields[1], CultureInfo.InvariantCulture))
    {
        throw new InvalidDataException(symbol);
    }
    if (dated)
    {
        DateTime delivery = DateTime.ParseExact("20" + symbol[^6..], "yyyyMMdd", CultureInfo.InvariantCulture);
        var expiry = UnixNanos.FromDateTime(DateTime.SpecifyKind(delivery.AddHours(8), DateTimeKind.Utc));
        instruments.Add(new CryptoFuture(spec, asset, bars[0].EventTime.AddNanos(-UnixNanos.NanosPerDay), expiry));
    }
    else
    {
        instruments.Add(new CurrencyPair(spec));
    }
    await archive.WriteBarsAsync(bars);
}
await archive.WriteInstrumentsAsync(instruments);
Console.WriteLine($"Catalog contains {instruments.Count} spot and dated instruments.");
