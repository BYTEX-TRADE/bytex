using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Bytex.Examples;

const string catalog = "./artifacts/funding/catalog-sim";
if (Directory.Exists(catalog) && Directory.EnumerateFileSystemEntries(catalog).Any())
{
    throw new InvalidOperationException($"Refusing to append to {catalog}. Reuse it or move it before generating again.");
}

const int days = 180;
var instrument = TestData.BtcUsdtPerp();
var series = new CandleSeries(instrument.Id, new SamplingRule(15, SamplingMethod.Minute, PriceType.Last));
var start = UnixNanos.FromDateTimeOffset(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));

// Generate the funding calendar independently, before generating any prices.
var random = new Random(17);
var funding = new List<FundingRateUpdate>(days * 3);
for (int slot = 0; slot < days * 3; slot++)
{
    UnixNanos time = start + TimeSpan.FromHours(8 * slot);
    decimal ordinary = random.Next(-50, 151) / 1_000_000m;
    decimal shock = (slot % 10) switch
    {
        2 => 0.0006m,
        7 => -0.0006m,
        _ => 0m,
    };
    funding.Add(new FundingRateUpdate(instrument.Id, ordinary + shock, null, time, time));
}

var bars = TestData.RandomWalkBars(instrument, series, days * 96, startPrice: 50_000m, seed: 7, start: start);
var archive = new MarketArchive(catalog);
await archive.WriteInstrumentsAsync([instrument]);
await archive.WriteBarsAsync(bars);
await archive.WriteFundingRatesAsync(funding);
Console.WriteLine($"{series} | {bars.Count} bars | {funding.Count} settlements | {Path.GetFullPath(catalog)}");
