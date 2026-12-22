using System.Globalization;
using Bytex.Adapters.Okx;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Data;

// Public, zero-credential OKX perpetual archive builder for FundingCarryReversion.
// Usage:
//   dotnet run --project examples/community/buibuibui9527-funding-carry-reversion/tool -- \
//     --output ./catalog-okx-funding --start 2026-09-25T00:00:00Z --end 2026-12-20T00:00:00Z
string outputDir = "./catalog-okx-funding";
string snapshotDir = string.Empty;
DateTimeOffset start = DateTimeOffset.Parse("2026-09-25T00:00:00Z", CultureInfo.InvariantCulture);
DateTimeOffset end = DateTimeOffset.Parse("2026-12-20T00:00:00Z", CultureInfo.InvariantCulture);
string symbol = "BTC-USDT-SWAP";

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--output" when i + 1 < args.Length:
            outputDir = args[++i];
            break;
        case "--snapshot" when i + 1 < args.Length:
            snapshotDir = args[++i];
            break;
        case "--start" when i + 1 < args.Length:
            start = DateTimeOffset.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--end" when i + 1 < args.Length:
            end = DateTimeOffset.Parse(args[++i], CultureInfo.InvariantCulture);
            break;
        case "--symbol" when i + 1 < args.Length:
            symbol = args[++i];
            break;
    }
}

MarketKey marketKey = OkxVenue.ToMarketKey(symbol);
CandleSeries candleSeries = new(marketKey, new SamplingRule(1, SamplingMethod.Hour, PriceType.Last), CandleOrigin.Provider);

OkxDataClientConfig settings = new() { InstrumentType = OkxInstrumentType.Swap };
using OkxHttp http = new(settings);
OkxInstrumentProvider provider = new(http, OkxInstrumentType.Swap);

Console.WriteLine($"Loading OKX SWAP instrument {marketKey}...");
await provider.LoadAsync(marketKey, CancellationToken.None);
Instrument instrument = provider.Find(marketKey)
    ?? throw new InvalidOperationException($"OKX did not return instrument {marketKey}.");

Console.WriteLine($"Fetching 1h bars for {marketKey} ({start:O} -> {end:O})...");
IReadOnlyList<Bar> bars = await OkxHistory.FetchBarsAsync(http, instrument, candleSeries, start, end);
Console.WriteLine($"Fetched {bars.Count} closed 1h bars.");

Console.WriteLine($"Fetching 8h realized funding rates for {marketKey} ({start:O} -> {end:O})...");
IReadOnlyList<FundingRateUpdate> funding = await OkxHistory.FetchFundingRatesAsync(http, marketKey, start, end);
Console.WriteLine($"Fetched {funding.Count} funding settlements.");

if (bars.Count == 0 || funding.Count == 0)
{
    throw new InvalidOperationException($"Incomplete OKX archive: bars={bars.Count}, funding={funding.Count}.");
}

string fullOutput = Path.GetFullPath(outputDir);
if (Directory.Exists(fullOutput))
{
    Directory.Delete(fullOutput, recursive: true);
}

MarketArchive archive = new(fullOutput);
await archive.WriteInstrumentsAsync([instrument]);
await archive.WriteBarsAsync(bars);
await archive.WriteFundingRatesAsync(funding);

decimal minRate = funding.Min(f => f.Rate);
decimal maxRate = funding.Max(f => f.Rate);
decimal avgRate = funding.Average(f => f.Rate);
int negCount = funding.Count(f => f.Rate < 0m);
int posCount = funding.Count(f => f.Rate > 0m);
Console.WriteLine($"Funding stats: count={funding.Count}, pos={posCount}, neg={negCount}, min={minRate:F6}, avg={avgRate:F6}, max={maxRate:F6}");
Console.WriteLine($"Bar window: {bars[0].EventTime.ToDateTimeOffset():O} -> {bars[^1].EventTime.ToDateTimeOffset():O}");
Console.WriteLine($"Funding window: {funding[0].EventTime.ToDateTimeOffset():O} -> {funding[^1].EventTime.ToDateTimeOffset():O}");

if (!string.IsNullOrWhiteSpace(snapshotDir))
{
    string fullSnapshot = Path.GetFullPath(snapshotDir);
    if (Directory.Exists(fullSnapshot))
    {
        Directory.Delete(fullSnapshot, recursive: true);
    }

    string revision = await ArchiveSnapshot.CreateAsync(fullOutput, fullSnapshot);
    Console.WriteLine($"Snapshot created at {fullSnapshot}");
    Console.WriteLine($"Snapshot revision (SHA-256): {revision}");
}
