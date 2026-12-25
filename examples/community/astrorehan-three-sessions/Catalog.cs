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

string folder = Path.GetFullPath(args.Single());
var catalogs = new[] { "10", "30" }.Select(level =>
{
    decimal rate = decimal.Parse(level, CultureInfo.InvariantCulture) / 10_000m;
    string path = Path.Combine(folder, "cat" + level);
    if (Path.Exists(path))
    {
        throw new IOException($"Catalog already exists at {path}. Use a fresh directory.");
    }
    return (rate, archive: new MarketArchive(path));
}).ToArray();

foreach (string record in File.ReadLines(Path.Combine(Path.GetDirectoryName(folder)!, "hourly.sha256")))
{
    string[] parts = record.Split("  ", StringSplitOptions.None);
    string file = Path.Combine(folder, parts[1]);
    string pair = Path.GetFileNameWithoutExtension(file);
    string asset = pair[..^4];
    if (Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file))) != parts[0])
    {
        throw new InvalidDataException(pair);
    }

    var key = MarketKey.Parse("bx-market:v2/BINANCE/" + pair);
    var step = asset == "BTC" ? new Quantity(0.00001m, 5) : new Quantity(0.0001m, 4);
    var tick = new Price(0.01m, 2);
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

    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{pair} {bars.Count} bars in {catalogs.Length} catalogs"));
}
