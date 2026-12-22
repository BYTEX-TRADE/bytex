#:project ../../Bytex.Examples/Bytex.Examples.csproj
#:property PublishAot=false

// .NET 10 file-based app. Only prepares the historical inputs for the JSON document.
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Bytex.Examples;

const string Catalog = "./catalog-counterweight";
const string Cache = "./reports/counterweight-zips";
const string Source = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/";
const string Expected = "8F0C8D0AAA3C8880DCF60F1ABBC26D9F6E0132F49DDF7C9DE0182D021F3BA6FC";

if (Directory.Exists(Catalog))
{
    throw new IOException($"Use the existing {Catalog} for replays or prepare in a fresh checkout.");
}

Directory.CreateDirectory(Cache);
using HttpClient client = new();
var instrument = TestData.BtcUsdt();
CandleSeries series = new(instrument.Id, new SamplingRule(4, SamplingMethod.Hour, PriceType.Last));
List<Bar> bars = [];
StringBuilder canonical = new();
long expectedOpen = DateTimeOffset.Parse("2022-01-01T00:00:00Z", CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

for (int month = 0; month < 48; month++)
{
    string id = "BTCUSDT-4h-" + new DateTime(2022, 1, 1).AddMonths(month).ToString("yyyy-MM", CultureInfo.InvariantCulture);
    string path = Path.Combine(Cache, id + ".zip");
    if (!File.Exists(path))
    {
        Console.WriteLine($"Fetching {id}");
        await File.WriteAllBytesAsync(path, await client.GetByteArrayAsync(Source + id + ".zip"));
    }

    using ZipArchive zip = ZipFile.OpenRead(path);
    var entry = zip.GetEntry(id + ".csv") ?? throw new InvalidDataException(path);
    using StreamReader reader = new(entry.Open());
    while (reader.ReadLine() is { } line)
    {
        string[] fields = line.Split(',');
        long open = long.Parse(fields[0], CultureInfo.InvariantCulture);
        // Binance spot archives changed from milliseconds to microseconds in January 2025.
        if (month >= 36)
        {
            open /= 1000;
        }

        if (open != expectedOpen)
        {
            throw new InvalidDataException($"Expected {expectedOpen} ms in {id}, got {open}.");
        }

        // Release the completed candle at its right edge, never at its open.
        expectedOpen += 4 * 60 * 60 * 1000;
        UnixNanos close = UnixNanos.FromMilliseconds(expectedOpen);
        canonical.Append(expectedOpen.ToString(CultureInfo.InvariantCulture)).Append(',')
            .Append(string.Join(',', fields, 1, 5)).Append('\n');
        decimal Read(int index) => decimal.Parse(fields[index], CultureInfo.InvariantCulture);
        bars.Add(new Bar(series, instrument.MakePrice(Read(1)), instrument.MakePrice(Read(2)),
            instrument.MakePrice(Read(3)), instrument.MakePrice(Read(4)), instrument.MakeQuantity(Read(5)), close, close));
    }
}

string digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString())));
if (bars.Count != 8766 || digest != Expected)
{
    throw new InvalidDataException($"Unexpected input: {bars.Count} candles, SHA-256 {digest}.");
}

MarketArchive archive = new(Catalog);
await archive.WriteInstrumentsAsync([instrument]);
await archive.WriteBarsAsync(bars);
Console.WriteLine($"{bars.Count} {series} candles. SHA-256 {digest}");
