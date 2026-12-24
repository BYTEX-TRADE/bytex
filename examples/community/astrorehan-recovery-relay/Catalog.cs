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

var folder = args[0];
var rate = decimal.Parse(args[1], CultureInfo.InvariantCulture) / 10000m;
var destination = Path.Combine(folder, "cat" + args[1]);
if (Path.Exists(destination))
{
    throw new IOException("Choose a fresh catalog path.");
}
var archive = new MarketArchive(destination);
foreach (string asset in new[] { "BTC", "ETH", "BNB", "LTC" })
{
    string pair = asset + "USDT";
    string file = Path.Combine(folder, pair + ".csv");
    string hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));
    if (!File.ReadAllLines(Path.Combine(Path.GetDirectoryName(folder)!, "hourly.sha256"))
        .Contains($"{hash}  {pair}.csv"))
    {
        throw new InvalidDataException(pair);
    }
    var key = MarketKey.Parse("bx-market:v2/BINANCE/" + pair);
    var step = asset == "BTC" ? new Quantity(0.00001m, 5) : asset == "ETH" ? new Quantity(0.0001m, 4) : new Quantity(0.001m, 3);
    var instrument = new CurrencyPair(new InstrumentSpec
    {
        Id = key, RawSymbol = new Symbol(pair),
        AssetClass = AssetClass.Crypto, InstrumentClass = InstrumentClass.Spot,
        BaseCurrency = Currency.FromCode(asset), QuoteCurrency = Currencies.USDT,
        PricePrecision = 2, PriceIncrement = new Price(0.01m, 2),
        SizePrecision = step.Precision, SizeIncrement = step, MinQuantity = step,
        MinNotional = new Money(5m, Currencies.USDT), MakerFee = rate, TakerFee = rate,
    });
    await archive.WriteInstrumentsAsync([instrument]);
    var series = new CandleSeries(key, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last));
    var bars = new List<Bar>();
    foreach (string line in File.ReadLines(file))
    {
        string[] fields = line.Split(',');
        decimal Number(int i) => decimal.Parse(fields[i], CultureInfo.InvariantCulture);
        Price Px(int i) => new(Number(i), 8);
        var ts = UnixNanos.FromMilliseconds(long.Parse(fields[0], CultureInfo.InvariantCulture));
        bars.Add(new Bar(series, Px(1), Px(2), Px(3), Px(4), new Quantity(Number(5), 8), ts, ts));
    }
    await archive.WriteBarsAsync(bars);
    Console.WriteLine($"{pair}: {bars.Count} hourly bars, SHA-256 {hash}");
}
