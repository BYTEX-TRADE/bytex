using System.Globalization;
using Bytex.Adapters.Binance;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

string output = "./catalog";
DateTimeOffset start = new(2022, 1, 1, 0, 0, 0, TimeSpan.Zero);
DateTimeOffset end = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
string[] rawSymbols = ["BTCUSDT", "ETHUSDT", "SOLUSDT", "BNBUSDT"];

int posIdx = 0;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--output" && i + 1 < args.Length) { output = args[++i]; }
    else if (args[i] == "--start" && i + 1 < args.Length) { start = DateTimeOffset.Parse(args[++i], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal); }
    else if (args[i] == "--end" && i + 1 < args.Length) { end = DateTimeOffset.Parse(args[++i], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal); }
    else if (args[i] == "--symbols" && i + 1 < args.Length) { rawSymbols = args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); }
}

ILogger log = NullLogger.Instance;

BinanceDataClientConfig cfg = new() { AccountType = BinanceAccountType.UsdMFutures };
using BinanceHttp http = new(cfg, log);
BinanceInstrumentProvider provider = new(http, BinanceAccountType.UsdMFutures, null, log);
await provider.LoadAllAsync(CancellationToken.None, new Dictionary<string, string> { ["quote"] = "USDT" });

MarketArchive archive = new(output);
List<Instrument> instruments = [];
foreach (string raw in rawSymbols)
{
    Instrument? found = provider.GetAll().FirstOrDefault(inst =>
        inst.InstrumentClass == InstrumentClass.Swap
        && !inst.IsInverse
        && string.Equals(inst.RawSymbol.Value, raw, StringComparison.OrdinalIgnoreCase));
    if (found is null)
    {
        throw new InvalidOperationException($"Binance USD-M perpetual {raw} not found in exchangeInfo.");
    }

    instruments.Add(found);
}

await archive.WriteInstrumentsAsync(instruments);
Console.WriteLine($"Stored {instruments.Count} USD-M perpetual instruments.");

foreach (Instrument inst in instruments)
{
    CandleSeries series = CandleSeries.Parse($"bx-candle:v2/BINANCE/{inst.Id.Symbol}/hour/4/last/provider");
    IReadOnlyList<Bar> bars = await BinanceHistory.FetchBarsAsync(http, inst, series, start, end);
    IReadOnlyList<FundingRateUpdate> funding = await BinanceHistory.FetchFundingRatesAsync(http, inst.Id, start, end);
    await archive.WriteBarsAsync(bars);
    await archive.WriteFundingRatesAsync(funding);
    Console.WriteLine($"  {inst.Id}: {bars.Count} 4h bars ({bars[0].EventTime.ToDateTimeUtc():yyyy-MM-dd} -> {bars[^1].EventTime.ToDateTimeUtc():yyyy-MM-dd}), {funding.Count} funding rates ({funding[0].EventTime.ToDateTimeUtc():yyyy-MM-dd} -> {funding[^1].EventTime.ToDateTimeUtc():yyyy-MM-dd})");
}

IReadOnlyList<CatalogProblem> problems = archive.Check();
Console.WriteLine($"Catalog check problems: {problems.Count}");
if (problems.Count > 0)
{
    foreach (var p in problems)
    {
        Console.Error.WriteLine($"  PROBLEM: {p.Kind} {p.Key} [{p.File}]: {p.Detail}");
    }
    return 1;
}
return 0;
