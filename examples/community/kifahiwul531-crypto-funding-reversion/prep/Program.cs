using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

// Downloads official Binance USDT-M Futures monthly archives (1h klines + 8h funding rates)
// from https://data.binance.vision and writes them into a BYTEX Parquet catalog.
// Usage: dotnet run --project prep/FetchBinancePerpCatalog.csproj -- --output ./catalog --year 2025

string outputDir = "./catalog";
int year = 2025;
string symbol = "BTCUSDT";

for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--output" && i + 1 < args.Length)
    {
        outputDir = args[++i];
    }
    else if (args[i] == "--year" && i + 1 < args.Length)
    {
        year = int.Parse(args[++i], CultureInfo.InvariantCulture);
    }
    else if (args[i] == "--symbol" && i + 1 < args.Length)
    {
        symbol = args[++i].ToUpperInvariant();
    }
}

Venue binance = new("BINANCE");
MarketKey marketKey = new(new Symbol($"{symbol}-PERP"), binance);
CandleSeries candleSeries = CandleSeries.Parse($"bx-candle:v2/BINANCE/{symbol}-PERP/hour/1/last/provider");

CryptoPerpetual instrument = new(new InstrumentSpec
{
    Id = marketKey,
    AssetClass = AssetClass.Crypto,
    InstrumentClass = InstrumentClass.Swap,
    QuoteCurrency = Currencies.USDT,
    BaseCurrency = Currencies.BTC,
    SettlementCurrency = Currencies.USDT,
    PricePrecision = 1,
    SizePrecision = 3,
    PriceIncrement = new Price(0.1m, 1),
    SizeIncrement = new Quantity(0.001m, 3),
    MinQuantity = new Quantity(0.001m, 3),
    MarginInit = 0.05m,
    MarginMaint = 0.025m,
    MakerFee = 0.0002m,
    TakerFee = 0.0005m,
});

using HttpClient http = new() { Timeout = TimeSpan.FromSeconds(60) };
List<Bar> bars = [];
List<FundingRateUpdate> funding = [];
SortedDictionary<string, string> archiveHashes = new(StringComparer.Ordinal);

for (int month = 1; month <= 12; month++)
{
    string ym = $"{year}-{month:D2}";
    string klineUrl = $"https://data.binance.vision/data/futures/um/monthly/klines/{symbol}/1h/{symbol}-1h-{ym}.zip";
    string fundingUrl = $"https://data.binance.vision/data/futures/um/monthly/fundingRate/{symbol}/{symbol}-fundingRate-{ym}.zip";

    byte[] klineZip = await http.GetByteArrayAsync(klineUrl).ConfigureAwait(false);
    archiveHashes[$"{symbol}-1h-{ym}.zip"] = Convert.ToHexStringLower(SHA256.HashData(klineZip));
    ParseKlines(klineZip, instrument, candleSeries, bars);

    byte[] fundingZip = await http.GetByteArrayAsync(fundingUrl).ConfigureAwait(false);
    archiveHashes[$"{symbol}-fundingRate-{ym}.zip"] = Convert.ToHexStringLower(SHA256.HashData(fundingZip));
    ParseFunding(fundingZip, marketKey, funding);

    Console.WriteLine($"Fetched {ym}: total bars={bars.Count}, total funding={funding.Count}");
}

// Ensure strict chronological ordering and deduplication by timestamp.
bars = bars
    .GroupBy(b => b.EventTime.Value)
    .OrderBy(g => g.Key)
    .Select(g => g.Last())
    .ToList();

funding = funding
    .GroupBy(f => f.EventTime.Value)
    .OrderBy(g => g.Key)
    .Select(g => g.Last())
    .ToList();

if (Directory.Exists(outputDir))
{
    Directory.Delete(outputDir, recursive: true);
}

Directory.CreateDirectory(outputDir);
MarketArchive archive = new(outputDir);
await archive.WriteInstrumentsAsync([instrument]).ConfigureAwait(false);
await archive.WriteBarsAsync(bars).ConfigureAwait(false);
await archive.WriteFundingRatesAsync(funding).ConfigureAwait(false);

Console.WriteLine();
Console.WriteLine($"Wrote BYTEX catalog to {Path.GetFullPath(outputDir)}");
Console.WriteLine($"  Instrument : {marketKey}");
Console.WriteLine($"  Bars (1h)  : {bars.Count} ({bars[0].EventTime.ToDateTimeOffset():u} -> {bars[^1].EventTime.ToDateTimeOffset():u})");
Console.WriteLine($"  Funding    : {funding.Count} ({funding[0].EventTime.ToDateTimeOffset():u} -> {funding[^1].EventTime.ToDateTimeOffset():u})");
Console.WriteLine($"  Funding min/max: {funding.Min(f => f.Rate):P4} / {funding.Max(f => f.Rate):P4}");
Console.WriteLine("  Source ZIP SHA-256 checksums:");
foreach ((string name, string hash) in archiveHashes)
{
    Console.WriteLine($"    {hash}  {name}");
}

static void ParseKlines(byte[] zipBytes, Instrument instrument, CandleSeries series, List<Bar> output)
{
    using MemoryStream ms = new(zipBytes);
    using ZipArchive zip = new(ms, ZipArchiveMode.Read);
    ZipArchiveEntry entry = zip.Entries[0];
    using StreamReader reader = new(entry.Open());
    while (reader.ReadLine() is { } line)
    {
        if (string.IsNullOrWhiteSpace(line) || !char.IsAsciiDigit(line[0]))
        {
            continue;
        }

        string[] cols = line.Split(',');
        long openMs = long.Parse(cols[0], CultureInfo.InvariantCulture);
        decimal open = decimal.Parse(cols[1], NumberStyles.Float, CultureInfo.InvariantCulture);
        decimal high = decimal.Parse(cols[2], NumberStyles.Float, CultureInfo.InvariantCulture);
        decimal low = decimal.Parse(cols[3], NumberStyles.Float, CultureInfo.InvariantCulture);
        decimal close = decimal.Parse(cols[4], NumberStyles.Float, CultureInfo.InvariantCulture);
        decimal volume = decimal.Parse(cols[5], NumberStyles.Float, CultureInfo.InvariantCulture);

        // Bar close timestamp = open_time + 1 hour.
        UnixNanos closeTs = UnixNanos.FromMilliseconds(openMs + 3_600_000L);
        output.Add(new Bar(
            series,
            instrument.MakePrice(open),
            instrument.MakePrice(high),
            instrument.MakePrice(low),
            instrument.MakePrice(close),
            instrument.MakeQuantity(volume),
            closeTs,
            closeTs));
    }
}

static void ParseFunding(byte[] zipBytes, MarketKey marketKey, List<FundingRateUpdate> output)
{
    using MemoryStream ms = new(zipBytes);
    using ZipArchive zip = new(ms, ZipArchiveMode.Read);
    ZipArchiveEntry entry = zip.Entries[0];
    using StreamReader reader = new(entry.Open());
    while (reader.ReadLine() is { } line)
    {
        if (string.IsNullOrWhiteSpace(line) || !char.IsAsciiDigit(line[0]))
        {
            continue;
        }

        string[] cols = line.Split(',');
        long calcMs = long.Parse(cols[0], CultureInfo.InvariantCulture);
        int intervalHours = int.Parse(cols[1], CultureInfo.InvariantCulture);
        decimal rate = decimal.Parse(cols[2], NumberStyles.Float, CultureInfo.InvariantCulture);

        UnixNanos ts = UnixNanos.FromMilliseconds(calcMs);
        UnixNanos nextTs = UnixNanos.FromMilliseconds(calcMs + (intervalHours * 3_600_000L));
        output.Add(new FundingRateUpdate(marketKey, rate, nextTs, ts, ts));
    }
}
