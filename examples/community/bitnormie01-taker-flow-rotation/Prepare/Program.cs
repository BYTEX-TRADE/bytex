using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using TakerFlowRotation.Prepare;

Dictionary<string, string> options = [];
for (int i = 0; i + 1 < args.Length; i += 2)
{
    options[args[i]] = args[i + 1];
}

if (!options.TryGetValue("--manifest", out string? manifestPath) || !options.TryGetValue("--archive", out string? archivePath) || !options.TryGetValue("--catalog", out string? catalogPath))
{
    Console.Error.WriteLine("Usage: Prepare --manifest <manifest.csv> --archive <download directory> --catalog <catalog directory>");
    return 2;
}

if (Directory.Exists(catalogPath) && Directory.EnumerateFileSystemEntries(catalogPath).Any())
{
    Console.Error.WriteLine($"{catalogPath} is not empty. Give a new directory: writing the same data twice would load it twice.");
    return 2;
}

Stopwatch clock = Stopwatch.StartNew();
IReadOnlyList<ManifestLine> manifest = ManifestLine.Read(manifestPath);
using Archive archive = new(archivePath);
await archive.DownloadAsync([.. manifest.SelectMany(l => l.Paths)]);

ConcurrentBag<string> wrong = [];
Parallel.ForEach(manifest, line =>
{
    if (archive.Hash(line) != line.Sha256)
    {
        wrong.Add($"{line.Kind} {line.Symbol}");
    }
});
if (!wrong.IsEmpty)
{
    Console.Error.WriteLine($"These files are not the ones this run was made with: {string.Join(", ", wrong.Order(StringComparer.Ordinal))}");
    return 1;
}

Console.WriteLine(Archive.Text($"All files match the manifest ({clock.Elapsed.TotalSeconds:0} s)"));

MarketArchive catalog = new(catalogPath);
Venue venue = new("BINANCE");
SamplingRule daily = new(1, SamplingMethod.Day, PriceType.Last);
SamplingRule hourly = new(1, SamplingMethod.Hour, PriceType.Last);
long totalHours = 0;
long totalDays = 0;
long totalFunding = 0;
int impossible = 0;
int repaired = 0;
List<Instrument> instruments = [];
Lock gate = new();
await Parallel.ForEachAsync(manifest.GroupBy(l => l.Symbol), new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, async (coin, ct) =>
{
    List<Candle> days = [.. Candles(coin, "1d")];

    // Five hours of the day are kept: the ones that end when funding is paid (00:00, 08:00, 16:00) so that it is charged
    // on the right price, the one that ends at 01:00, which orders are sized on, and the one after it, which fills them.
    List<Candle> hours = [.. Candles(coin, "1h").Where(c => (c.OpenTime / 3_600_000L % 24L) is 23 or 0 or 1 or 7 or 15)];
    byte priceDigits = days.Concat(hours).Max(c => c.PriceDigits);
    byte sizeDigits = days.Concat(hours).Max(c => Digits(c.Volume));

    CryptoPerpetual perpetual = Contract(new MarketKey(new Symbol(coin.Key), venue), coin.Key, priceDigits, sizeDigits);
    CryptoPerpetual buying = Contract(new MarketKey(new Symbol(coin.Key + "-BUY"), venue), coin.Key, priceDigits, FlowDigits);
    CryptoPerpetual selling = Contract(new MarketKey(new Symbol(coin.Key + "-SELL"), venue), coin.Key, priceDigits, FlowDigits);
    lock (gate)
    {
        instruments.AddRange([perpetual, buying, selling]);
    }

    await catalog.WriteBarsAsync(hours.Select(c => c.ToBar(new CandleSeries(perpetual.Id, hourly), priceDigits, c.Volume, sizeDigits)), ct);
    await catalog.WriteBarsAsync(days.Select(c => c.ToBar(new CandleSeries(buying.Id, daily), priceDigits, c.BoughtQuote, FlowDigits)), ct);
    await catalog.WriteBarsAsync(days.Select(c => c.ToBar(new CandleSeries(selling.Id, daily), priceDigits, c.QuoteVolume - c.BoughtQuote, FlowDigits)), ct);

    // Binance stamps a payment a few milliseconds after the hour it belongs to.
    List<FundingRateUpdate> funding = [.. coin.Where(l => l.Kind == "funding").SelectMany(l => l.Paths).SelectMany(archive.Rows)
        .Select(r => (Time: Hour(Milliseconds(r[0])), Rate: decimal.Parse(r[2], NumberStyles.Float, CultureInfo.InvariantCulture)))
        .DistinctBy(r => r.Time).OrderBy(r => r.Time)
        .Select(r => new FundingRateUpdate(perpetual.Id, r.Rate, null, UnixNanos.FromMilliseconds(r.Time), UnixNanos.FromMilliseconds(r.Time)))];
    await catalog.WriteFundingRatesAsync(funding, ct);
    Interlocked.Add(ref totalHours, hours.Count);
    Interlocked.Add(ref totalDays, days.Count);
    Interlocked.Add(ref totalFunding, funding.Count);
});
await catalog.WriteInstrumentsAsync(instruments.OrderBy(i => i.Id.Symbol.Value, StringComparer.Ordinal));
Console.WriteLine(Archive.Text($"{instruments.Count / 3} perpetuals: {totalHours} hourly candles, {totalDays} days of taker flow, {totalFunding} funding payments ({clock.Elapsed.TotalSeconds:0} s)"));
Console.WriteLine(Archive.Text($"{impossible} rows dropped (more bought than traded), {repaired} coin volumes recomputed from USDT volume"));
return 0;

static bool Count(ref int counter, bool answer = false)
{
    Interlocked.Increment(ref counter);
    return answer;
}

IEnumerable<Candle> Candles(IEnumerable<ManifestLine> lines, string kind) =>
    lines.Where(l => l.Kind == kind).SelectMany(l => l.Paths).SelectMany(archive.Rows).Select(Candle.From)

        // Binance goes on printing flat empty candles for a coin it has delisted. Nothing traded, so nothing is kept. A row
        // that says more was bought than traded is damaged, and the day counts as missing.
        .Where(c => c.QuoteVolume > 0m)
        .Where(c => c.BoughtQuote <= c.QuoteVolume || Count(ref impossible))

        // On five days of 2023 the archive's coin volume is wrong while its USDT volume is right.
        .Select(c => c.AveragePriceIsInRange || !Count(ref repaired, true) ? c : c with { Volume = decimal.Round(c.QuoteVolume / c.Close, Digits(c.Volume)) })
        .DistinctBy(c => c.OpenTime).OrderBy(c => c.OpenTime);

static CryptoPerpetual Contract(MarketKey id, string symbol, byte priceDigits, byte sizeDigits) => new(new InstrumentSpec
{
    Id = id,
    RawSymbol = new Symbol(symbol),
    AssetClass = AssetClass.Crypto,
    InstrumentClass = InstrumentClass.Swap,
    BaseCurrency = Currency.FromCode(symbol[..^4]),
    QuoteCurrency = Currencies.USDT,
    SettlementCurrency = Currencies.USDT,
    PricePrecision = priceDigits,
    SizePrecision = sizeDigits,
    PriceIncrement = new Price(Step(priceDigits), priceDigits),
    SizeIncrement = new Quantity(Step(sizeDigits), sizeDigits),

    // Binance's published rates for an ordinary account on USD-M futures, and its venue-wide margin defaults.
    MakerFee = 0.0002m,
    TakerFee = 0.0005m,
    MarginInit = 0.05m,
    MarginMaint = 0.025m,
    MarginSource = MarginSource.VenueWideDefault,
});

static decimal Step(byte digits)
{
    decimal step = 1m;
    for (int i = 0; i < digits; i++)
    {
        step /= 10m;
    }

    return step;
}

static long Hour(long milliseconds) => (milliseconds + 1_800_000L) / 3_600_000L * 3_600_000L;

internal sealed partial class Program
{
    /// <summary>Taker flow is kept to the cent.</summary>
    private const byte FlowDigits = 2;

    /// <summary>Decimal places in use once trailing zeros are dropped.</summary>
    private static byte Digits(decimal value) => (value / 1.000000000000000000000000000000000m).Scale;

    /// <summary>Some files from 2025 on are stamped in microseconds.</summary>
    private static long Milliseconds(string text)
    {
        long value = long.Parse(text, CultureInfo.InvariantCulture);
        return value > 100_000_000_000_000L ? value / 1_000L : value;
    }

    private sealed record Candle(long OpenTime, long CloseTime, decimal Open, decimal High, decimal Low, decimal Close, decimal Volume, decimal QuoteVolume, decimal BoughtQuote)
    {
        public byte PriceDigits => new[] { Open, High, Low, Close }.Max(Digits);

        /// <summary>Whether volume in USDT over volume in coin is a price the candle could have traded at, within 2%.</summary>
        public bool AveragePriceIsInRange => Volume > 0m && QuoteVolume >= Volume * Low * 0.98m && QuoteVolume <= Volume * High * 1.02m;

        public static Candle From(string[] row)
        {
            long open = Milliseconds(row[0]);
            decimal[] v = [.. new[] { 1, 2, 3, 4, 5, 7, 10 }.Select(i => decimal.Parse(row[i], NumberStyles.Float, CultureInfo.InvariantCulture))];
            return new Candle(open, Milliseconds(row[6]) + 1L, v[0], v[1], v[2], v[3], v[4], decimal.Round(v[5], FlowDigits), decimal.Round(v[6], FlowDigits));
        }

        /// <summary>Binance stamps a candle when it opens and the engine when it closes, which is when it can first be known.</summary>
        public Bar ToBar(CandleSeries series, byte priceDigits, decimal volume, byte volumeDigits)
        {
            UnixNanos closed = UnixNanos.FromMilliseconds(CloseTime);
            return new Bar(series, new Price(Open, priceDigits), new Price(High, priceDigits), new Price(Low, priceDigits), new Price(Close, priceDigits), new Quantity(volume, volumeDigits), closed, closed);
        }
    }
}
