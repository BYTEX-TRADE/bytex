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
DateTimeOffset end = new(2026, 12, 20, 4, 0, 0, TimeSpan.Zero);
string[] rawSymbols = ["BTCUSDT", "ETHUSDT", "SOLUSDT", "BNBUSDT"];

for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--output" && i + 1 < args.Length) { output = args[++i]; }
    else if (args[i] == "--start" && i + 1 < args.Length) { start = DateTimeOffset.Parse(args[++i], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal); }
    else if (args[i] == "--end" && i + 1 < args.Length) { end = DateTimeOffset.Parse(args[++i], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal); }
    else if (args[i] == "--symbols" && i + 1 < args.Length) { rawSymbols = args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); }
}

ILogger log = NullLogger.Instance;
MarketArchive archive = new(output);

BinanceDataClientConfig spotCfg = new() { AccountType = BinanceAccountType.Spot };
using BinanceHttp spotHttp = new(spotCfg, log);
BinanceInstrumentProvider spotProvider = new(spotHttp, BinanceAccountType.Spot, null, log);
await spotProvider.LoadAllAsync(CancellationToken.None, new Dictionary<string, string> { ["quote"] = "USDT" });

BinanceDataClientConfig perpCfg = new() { AccountType = BinanceAccountType.UsdMFutures };
using BinanceHttp perpHttp = new(perpCfg, log);
BinanceInstrumentProvider perpProvider = new(perpHttp, BinanceAccountType.UsdMFutures, null, log);
await perpProvider.LoadAllAsync(CancellationToken.None, new Dictionary<string, string> { ["quote"] = "USDT" });

List<Instrument> spotInstruments = [];
List<Instrument> perpInstruments = [];

foreach (string raw in rawSymbols)
{
    Instrument? spot = spotProvider.GetAll().FirstOrDefault(inst =>
        inst.InstrumentClass == InstrumentClass.Spot
        && string.Equals(inst.RawSymbol.Value, raw, StringComparison.OrdinalIgnoreCase));
    if (spot is null)
    {
        throw new InvalidOperationException($"Binance Spot {raw} not found in exchangeInfo.");
    }

    Instrument? perp = perpProvider.GetAll().FirstOrDefault(inst =>
        inst.InstrumentClass == InstrumentClass.Swap
        && !inst.IsInverse
        && string.Equals(inst.RawSymbol.Value, raw, StringComparison.OrdinalIgnoreCase));
    if (perp is null)
    {
        throw new InvalidOperationException($"Binance USD-M perpetual {raw} not found in exchangeInfo.");
    }

    spotInstruments.Add(spot);
    perpInstruments.Add(perp);
}

await archive.WriteInstrumentsAsync([.. spotInstruments, .. perpInstruments]);
Console.WriteLine($"Stored {spotInstruments.Count} Spot + {perpInstruments.Count} USD-M Perpetual instruments.");

foreach (Instrument inst in spotInstruments)
{
    CandleSeries series = CandleSeries.Parse($"bx-candle:v2/BINANCE/{inst.Id.Symbol}/hour/4/last/provider");
    IReadOnlyList<Bar> bars = await BinanceHistory.FetchBarsAsync(spotHttp, inst, series, start, end);
    await archive.WriteBarsAsync(bars);
    Console.WriteLine($"  SPOT {inst.Id}: {bars.Count} 4h bars ({bars[0].EventTime.ToDateTimeUtc():yyyy-MM-dd} -> {bars[^1].EventTime.ToDateTimeUtc():yyyy-MM-dd})");
}

foreach (Instrument inst in perpInstruments)
{
    CandleSeries series = CandleSeries.Parse($"bx-candle:v2/BINANCE/{inst.Id.Symbol}/hour/4/last/provider");
    IReadOnlyList<Bar> bars = await BinanceHistory.FetchBarsAsync(perpHttp, inst, series, start, end);
    IReadOnlyList<FundingRateUpdate> funding = await BinanceHistory.FetchFundingRatesAsync(perpHttp, inst.Id, start, end);
    await archive.WriteBarsAsync(bars);
    await archive.WriteFundingRatesAsync(funding);
    Console.WriteLine($"  PERP {inst.Id}: {bars.Count} 4h bars ({bars[0].EventTime.ToDateTimeUtc():yyyy-MM-dd} -> {bars[^1].EventTime.ToDateTimeUtc():yyyy-MM-dd}), {funding.Count} funding rates");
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
