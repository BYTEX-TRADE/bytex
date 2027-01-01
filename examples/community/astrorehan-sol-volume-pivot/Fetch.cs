#:project ../../../src/Bytex.Adapters.Bybit/Bytex.Adapters.Bybit.csproj
#:project ../../../src/Bytex.Data/Bytex.Data.csproj
#:property PublishAot=false

using System.Globalization;
using Bytex.Adapters.Bybit;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

if (args.Length != 2 || args[1] is not ("2022" or "2023" or "2024" or "2025" or "2026") || string.IsNullOrWhiteSpace(args[0]))
{
    Console.Error.WriteLine("Usage: dotnet run --file Fetch.cs -- <new-catalog-directory> <year>");
    return 1;
}

string destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(args[0]));
if (Path.Exists(destination))
{
    Console.Error.WriteLine($"Refusing to append to {destination}. Choose a new directory.");
    return 1;
}

var start = UnixNanos.Parse(args[1] + "-01-01T00:00:00Z");
var end = UnixNanos.FromDateTimeOffset(start.ToDateTimeOffset().AddMonths(args[1] == "2026" ? 11 : 12));
var series = CandleSeries.Parse("bx-candle:v2/BYBIT/SOLUSDT-PERP/hour/4/last/provider");

// Freeze the public linear instruments-info and lowest risk-limit tier.
// The adapter normally stamps a live instrument with the wall clock.
var contract = new CryptoPerpetual(new InstrumentSpec
{
    Id = series.MarketKey,
    RawSymbol = new Symbol("SOLUSDT"),
    AssetClass = AssetClass.Crypto,
    InstrumentClass = InstrumentClass.Swap,
    BaseCurrency = Currencies.SOL,
    QuoteCurrency = Currencies.USDT,
    SettlementCurrency = Currencies.USDT,
    PricePrecision = 2,
    PriceIncrement = new Price(0.01m, 2),
    MinPrice = new Price(0.01m, 2),
    MaxPrice = new Price(199999.98m, 2),
    SizePrecision = 1,
    SizeIncrement = new Quantity(0.1m, 1),
    MinQuantity = new Quantity(0.1m, 1),
    MaxQuantity = new Quantity(96000m, 1),
    MinNotional = new Money(5m, Currencies.USDT),
    MarginSource = MarginSource.VenuePerContract,
    MarginInit = 0.01m,
    MarginMaint = 0.005m,
    MaxLeverage = 100m,
    MakerFee = 0.0002m,
    TakerFee = 0.00055m,
    EventTime = start,
    CreatedTime = start,
});

using var http = new BybitHttp(new BybitDataClientConfig { ProductType = BybitProductType.Linear });
// BarWindow bounds the first close and last open inclusively. Funding uses settlement times.
long interval = series.Spec.IntervalNanos;
const long fundingInterval = 8 * UnixNanos.NanosPerHour;
var bars = await BybitHistory.FetchBarsAsync(http, contract, series,
    start.AddNanos(interval), end.AddNanos(-interval), limit: null, now: end);
var rates = await BybitHistory.FetchFundingRatesAsync(http, contract.Id,
    start.AddNanos(fundingInterval).ToDateTimeOffset(), end.ToDateTimeOffset());

CheckGrid(bars, interval, "bars");
// SOL settled every two hours for forty days in late 2022.
var frequentFrom = UnixNanos.Parse("2022-11-10T08:00:00Z");
var frequentUntil = UnixNanos.Parse("2022-12-20T08:00:00Z");
UnixNanos cursor = start;
foreach (var rate in rates)
{
    bool frequent = cursor >= frequentFrom && cursor < frequentUntil;
    cursor = cursor.AddNanos(frequent ? 2 * UnixNanos.NanosPerHour : fundingInterval);
    if (rate.EventTime != cursor || rate.CreatedTime != cursor)
    {
        throw new InvalidDataException($"Expected settlement at {cursor}, got {rate.EventTime}.");
    }
}
if (cursor != end)
{
    throw new InvalidDataException($"Funding ends at {cursor}, expected {end}.");
}

// Publish only a complete archive. Move also refuses a destination created during the fetch.
string staging = destination + "." + Guid.NewGuid().ToString("N");
try
{
    var archive = new MarketArchive(staging);
    await archive.WriteInstrumentsAsync([contract]);
    await archive.WriteBarsAsync(bars);
    await archive.WriteFundingRatesAsync(rates);
    Directory.Move(staging, destination);
}
finally
{
    if (Directory.Exists(staging))
    {
        Directory.Delete(staging, recursive: true);
    }
}

Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Wrote {bars.Count} bars and {rates.Count} funding rates to {destination}"));
return 0;

void CheckGrid<T>(IReadOnlyList<T> rows, long step, string kind) where T : IData
{
    long expected = (end.Value - start.Value) / step;
    if (rows.Count != expected)
    {
        throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"Expected {expected} {kind}, got {rows.Count}."));
    }

    for (int i = 0; i < rows.Count; i++)
    {
        UnixNanos due = start.AddNanos((i + 1) * step);
        if (rows[i].EventTime != due || rows[i].CreatedTime != due)
        {
            throw new InvalidDataException($"Expected {kind} at {due}, got {rows[i].EventTime} / {rows[i].CreatedTime}.");
        }
    }
}
