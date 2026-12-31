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

if (args.Length is < 1 or > 2)
{
    throw new ArgumentException("Pass the directory containing hourly.sha256 and an optional venue.");
}

string root = Path.GetFullPath(args[0]);
string venue = args.Length == 1 ? "BINANCE" : args[1];
var catalogs = new[] { 10, 30 }.Select(bp =>
{
    string path = Path.Combine(root, "obj", "cat" + bp.ToString(CultureInfo.InvariantCulture));
    if (Path.Exists(path))
    {
        throw new IOException($"Use a fresh catalog directory. Found {path}.");
    }
    return (fee: bp / 10_000m, archive: new MarketArchive(path));
}).ToArray();

foreach (string record in File.ReadLines(Path.Combine(root, "hourly.sha256")))
{
    string[] parts = record.Split("  ", StringSplitOptions.None);
    string name = parts[1];
    if (Path.GetFileName(name) != name || !name.EndsWith("USDT.csv", StringComparison.Ordinal))
    {
        throw new InvalidDataException(name);
    }
    string file = Path.Combine(root, "obj", name);
    string pair = Path.GetFileNameWithoutExtension(file);
    string asset = pair[..^4];
    if (Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))) != parts[0])
    {
        throw new InvalidDataException(pair);
    }

    var key = MarketKey.Parse("bx-market:v2/" + venue + "/" + pair);
    var step = asset switch
    {
        "BTC" => new Quantity(0.00001m, 5),
        "ETH" or "PAXG" => new Quantity(0.0001m, 4),
        "TRX" or "XRP" or "ADA" => new Quantity(0.1m, 1),
        "BNB" or "LTC" or "LINK" or "SOL" => new Quantity(0.001m, 3),
        _ => throw new InvalidDataException(asset),
    };
    var tick = asset switch
    {
        "TRX" or "XRP" or "ADA" => new Price(.00001m, 5),
        "LINK" => new Price(.001m, 3),
        _ => new Price(.01m, 2),
    };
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

    foreach (var (fee, archive) in catalogs)
    {
        var spot = new CurrencyPair(new InstrumentSpec
        {
            Id = key,
            RawSymbol = new Symbol(pair),
            AssetClass = AssetClass.Crypto,
            InstrumentClass = InstrumentClass.Spot,
            BaseCurrency = Currency.FromCode(asset),
            QuoteCurrency = Currencies.USDT,
            PricePrecision = tick.Precision,
            PriceIncrement = tick,
            SizePrecision = step.Precision,
            SizeIncrement = step,
            MinQuantity = step,
            MinNotional = new Money(5m, Currencies.USDT),
            MakerFee = fee,
            TakerFee = fee,
        });
        await archive.WriteInstrumentsAsync([spot]);
        await archive.WriteBarsAsync(bars);
    }
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{pair} {bars.Count} bars, two catalogs"));
}
