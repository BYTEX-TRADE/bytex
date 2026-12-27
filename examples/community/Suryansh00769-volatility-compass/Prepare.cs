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

const string Cache = "./reports/volatility-compass-zips";
const string Source = "https://data.binance.vision/data/spot/monthly/klines/BTCUSDT/4h/";
var (suffix, year, monthStart, monthCount, expectedBars, expectedDigest) = args switch
{
    [] => ("", 2022, 1, 48, 8766, "8F0C8D0AAA3C8880DCF60F1ABBC26D9F6E0132F49DDF7C9DE0182D021F3BA6FC"),
    ["--holdout"] => ("-holdout", 2026, 1, 11, 2004, "37282F62750A2F176FF9F58B741B19FAE23B37E6FAB2F6AC90D8B0657B20BDFB"),
    ["--check"] => ("-check", 2017, 9, 4, 731, "48ACE208F3CB7B65D6F3FA998214511EBD771B451366365D7DD6C6E8A134590B"),
    ["--audit"] => ("-audit", 2018, 1, 24, 4365, "826568D5150A48D6DEBB8DB75B7A417409820F43C55C468C988CF2CB60C01997"),
    ["--early"] => ("-early", 2020, 3, 22, 4026, "0884210174E2477E3F78E4556F82E5ABD8BF29F535F59EAD47471CE41958539C"),
    _ => throw new ArgumentException("Expected no arguments, --holdout, --audit, --check or --early."),
};
string catalog = "./catalog-volatility-compass" + suffix;
DateTime firstMonth = new(year, monthStart, 1, 0, 0, 0, DateTimeKind.Utc);

if (Directory.Exists(catalog))
{
    throw new IOException($"Use the existing {catalog} for replays or prepare in a fresh checkout.");
}

Directory.CreateDirectory(Cache);
using HttpClient client = new();
var instrument = TestData.BtcUsdt();
CandleSeries series = new(instrument.Id, new SamplingRule(4, SamplingMethod.Hour, PriceType.Last));
List<Bar> bars = [];
StringBuilder canonical = new();
long expectedOpen = new DateTimeOffset(firstMonth).ToUnixTimeMilliseconds();

for (int month = 0; month < monthCount; month++)
{
    DateTime archiveMonth = firstMonth.AddMonths(month);
    string id = "BTCUSDT-4h-" + archiveMonth.ToString("yyyy-MM", CultureInfo.InvariantCulture);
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
        if (archiveMonth.Year >= 2025)
        {
            open /= 1000;
        }

        // Keep real timestamps through gaps in the two oldest archives.
        // The full digest below checks their exact locations. Never fabricate missing candles.
        if ((suffix == "-audit" || suffix == "-check") && open > expectedOpen && (open - expectedOpen) % 14400000 == 0)
        {
            expectedOpen = open;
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
if (bars.Count != expectedBars || digest != expectedDigest)
{
    throw new InvalidDataException($"Unexpected input: {bars.Count} candles, SHA-256 {digest}.");
}

MarketArchive archive = new(catalog);
await archive.WriteInstrumentsAsync([instrument]);
await archive.WriteBarsAsync(bars);
Console.WriteLine($"{bars.Count} {series} candles. SHA-256 {digest}");
