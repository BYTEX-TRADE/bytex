using System.Globalization;
using Bytex.Adapters.Binance;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Data;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

string output = "./catalog";
string? cloneSpotPath = null;
string? clonePerpPath = null;
DateTimeOffset start = new(2022, 1, 1, 0, 0, 0, TimeSpan.Zero);
DateTimeOffset end = new(2026, 12, 20, 4, 0, 0, TimeSpan.Zero);
string[] spotSymbols = ["BTCUSDT", "ETHUSDT", "SOLUSDT", "BNBUSDT"];
string[] perpSymbols = ["BTCUSDT", "ETHUSDT"];
Venue perpTargetVenue = new("BINANCEUSDM");

for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--output" && i + 1 < args.Length) { output = args[++i]; }
    else if (args[i] == "--clone-spot" && i + 1 < args.Length) { cloneSpotPath = args[++i]; }
    else if (args[i] == "--clone-perp" && i + 1 < args.Length) { clonePerpPath = args[++i]; }
    else if (args[i] == "--start" && i + 1 < args.Length) { start = DateTimeOffset.Parse(args[++i], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal); }
    else if (args[i] == "--end" && i + 1 < args.Length) { end = DateTimeOffset.Parse(args[++i], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal); }
    else if (args[i] == "--spot-symbols" && i + 1 < args.Length) { spotSymbols = args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); }
    else if (args[i] == "--perp-symbols" && i + 1 < args.Length) { perpSymbols = args[++i].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); }
    else if (args[i] == "--perp-venue" && i + 1 < args.Length) { perpTargetVenue = new Venue(args[++i]); }
}

MarketArchive archive = new(output);
UnixNanos startNs = UnixNanos.FromDateTimeOffset(start);
UnixNanos endNs = UnixNanos.FromDateTimeOffset(end);

static CryptoPerpetual RetagPerpetual(Instrument src, Venue targetVenue)
{
    MarketKey newKey = new(src.Id.Symbol, targetVenue);
    return new CryptoPerpetual(new InstrumentSpec
    {
        Id = newKey,
        RawSymbol = src.RawSymbol,
        AssetClass = src.AssetClass,
        InstrumentClass = InstrumentClass.Swap,
        QuoteCurrency = src.QuoteCurrency,
        BaseCurrency = src.BaseCurrency,
        SettlementCurrency = src.SettlementCurrency,
        IsInverse = src.IsInverse,
        PricePrecision = src.PricePrecision,
        SizePrecision = src.SizePrecision,
        PriceIncrement = src.PriceIncrement,
        SizeIncrement = src.SizeIncrement,
        Multiplier = src.Multiplier,
        LotSize = src.LotSize,
        MaxQuantity = src.MaxQuantity,
        MinQuantity = src.MinQuantity,
        MaxNotional = src.MaxNotional,
        MinNotional = src.MinNotional,
        MaxPrice = src.MaxPrice,
        MinPrice = src.MinPrice,
        MarginInit = src.MarginInit,
        MarginMaint = src.MarginMaint,
        MarginSource = src.MarginSource,
        MaxLeverage = src.MaxLeverage,
        MakerFee = src.MakerFee,
        TakerFee = src.TakerFee,
    });
}

if (!string.IsNullOrWhiteSpace(cloneSpotPath) && !string.IsNullOrWhiteSpace(clonePerpPath))
{
    MarketArchive srcSpot = new(cloneSpotPath);
    MarketArchive srcPerp = new(clonePerpPath);

    List<Instrument> outInstruments = [];
    List<(Instrument Inst, CandleSeries SrcSeries)> spotTasks = [];
    foreach (string raw in spotSymbols)
    {
        MarketKey key = MarketKey.Parse($"bx-market:v2/BINANCE/{raw}");
        Instrument inst = srcSpot.Instrument(key)
            ?? throw new InvalidOperationException($"Spot instrument {key} not found in {cloneSpotPath}.");
        outInstruments.Add(inst);
        spotTasks.Add((inst, CandleSeries.Parse($"bx-candle:v2/BINANCE/{inst.Id.Symbol}/hour/4/last/provider")));
    }

    List<(MarketKey SrcKey, CryptoPerpetual TargetInst, CandleSeries SrcSeries, CandleSeries TargetSeries)> perpTasks = [];
    foreach (string raw in perpSymbols)
    {
        MarketKey srcKey = MarketKey.Parse($"bx-market:v2/BINANCE/{raw}-PERP");
        Instrument srcInst = srcPerp.Instrument(srcKey)
            ?? throw new InvalidOperationException($"Perp instrument {srcKey} not found in {clonePerpPath}.");
        CryptoPerpetual retagged = RetagPerpetual(srcInst, perpTargetVenue);
        outInstruments.Add(retagged);
        perpTasks.Add((
            srcKey,
            retagged,
            CandleSeries.Parse($"bx-candle:v2/BINANCE/{srcInst.Id.Symbol}/hour/4/last/provider"),
            CandleSeries.Parse($"bx-candle:v2/{perpTargetVenue.Value}/{retagged.Id.Symbol}/hour/4/last/provider")));
    }

    await archive.WriteInstrumentsAsync(outInstruments);
    Console.WriteLine($"Cloned {spotTasks.Count} Spot (BINANCE) + {perpTasks.Count} USD-M Perp ({perpTargetVenue.Value}) instruments.");

    foreach (var (inst, series) in spotTasks)
    {
        IReadOnlyList<Bar> bars = await srcSpot.BarsAsync(series, startNs, endNs);
        await archive.WriteBarsAsync(bars);
        Console.WriteLine($"  SPOT {inst.Id}: {bars.Count} 4h bars ({bars[0].EventTime.ToDateTimeUtc():yyyy-MM-dd} -> {bars[^1].EventTime.ToDateTimeUtc():yyyy-MM-dd})");
    }

    foreach (var (srcKey, targetInst, srcSeries, targetSeries) in perpTasks)
    {
        IReadOnlyList<Bar> rawBars = await srcPerp.BarsAsync(srcSeries, startNs, endNs);
        List<Bar> retaggedBars = new(rawBars.Count);
        foreach (Bar b in rawBars)
        {
            retaggedBars.Add(new Bar(targetSeries, b.Open, b.High, b.Low, b.Close, b.Volume, b.EventTime, b.CreatedTime, b.IsRevision));
        }

        await archive.WriteBarsAsync(retaggedBars);

        IReadOnlyList<FundingRateUpdate> rawFunding = await srcPerp.FundingRatesAsync(srcKey, startNs, endNs);
        List<FundingRateUpdate> retaggedFunding = new(rawFunding.Count);
        foreach (FundingRateUpdate f in rawFunding)
        {
            retaggedFunding.Add(new FundingRateUpdate(targetInst.Id, f.Rate, f.NextFundingTime, f.EventTime, f.CreatedTime));
        }

        await archive.WriteFundingRatesAsync(retaggedFunding);
        Console.WriteLine($"  PERP {targetInst.Id}: {retaggedBars.Count} 4h bars ({retaggedBars[0].EventTime.ToDateTimeUtc():yyyy-MM-dd} -> {retaggedBars[^1].EventTime.ToDateTimeUtc():yyyy-MM-dd}), {retaggedFunding.Count} funding rates");
    }
}
else
{
    ILogger log = NullLogger.Instance;

    BinanceDataClientConfig spotCfg = new() { AccountType = BinanceAccountType.Spot };
    using BinanceHttp spotHttp = new(spotCfg, log);
    BinanceInstrumentProvider spotProvider = new(spotHttp, BinanceAccountType.Spot, null, log);
    await spotProvider.LoadAllAsync(CancellationToken.None, new Dictionary<string, string> { ["quote"] = "USDT" });

    BinanceDataClientConfig perpCfg = new() { AccountType = BinanceAccountType.UsdMFutures };
    using BinanceHttp perpHttp = new(perpCfg, log);
    BinanceInstrumentProvider perpProvider = new(perpHttp, BinanceAccountType.UsdMFutures, null, log);
    await perpProvider.LoadAllAsync(CancellationToken.None, new Dictionary<string, string> { ["quote"] = "USDT" });

    List<Instrument> spotInstruments = [];
    foreach (string raw in spotSymbols)
    {
        Instrument? spot = spotProvider.GetAll().FirstOrDefault(inst =>
            inst.InstrumentClass == InstrumentClass.Spot
            && string.Equals(inst.RawSymbol.Value, raw, StringComparison.OrdinalIgnoreCase));
        if (spot is null)
        {
            throw new InvalidOperationException($"Binance Spot {raw} not found in exchangeInfo.");
        }

        spotInstruments.Add(spot);
    }

    List<(Instrument RawPerp, CryptoPerpetual RetaggedPerp)> perpPairs = [];
    foreach (string raw in perpSymbols)
    {
        Instrument? perp = perpProvider.GetAll().FirstOrDefault(inst =>
            inst.InstrumentClass == InstrumentClass.Swap
            && !inst.IsInverse
            && string.Equals(inst.RawSymbol.Value, raw, StringComparison.OrdinalIgnoreCase));
        if (perp is null)
        {
            throw new InvalidOperationException($"Binance USD-M perpetual {raw} not found in exchangeInfo.");
        }

        perpPairs.Add((perp, RetagPerpetual(perp, perpTargetVenue)));
    }

    await archive.WriteInstrumentsAsync([.. spotInstruments, .. perpPairs.Select(p => (Instrument)p.RetaggedPerp)]);
    Console.WriteLine($"Stored {spotInstruments.Count} Spot (BINANCE) + {perpPairs.Count} USD-M Perp ({perpTargetVenue.Value}) instruments.");

    foreach (Instrument inst in spotInstruments)
    {
        CandleSeries series = CandleSeries.Parse($"bx-candle:v2/BINANCE/{inst.Id.Symbol}/hour/4/last/provider");
        IReadOnlyList<Bar> bars = await BinanceHistory.FetchBarsAsync(spotHttp, inst, series, start, end);
        await archive.WriteBarsAsync(bars);
        Console.WriteLine($"  SPOT {inst.Id}: {bars.Count} 4h bars ({bars[0].EventTime.ToDateTimeUtc():yyyy-MM-dd} -> {bars[^1].EventTime.ToDateTimeUtc():yyyy-MM-dd})");
    }

    foreach (var (rawPerp, retaggedPerp) in perpPairs)
    {
        CandleSeries srcSeries = CandleSeries.Parse($"bx-candle:v2/BINANCE/{rawPerp.Id.Symbol}/hour/4/last/provider");
        CandleSeries targetSeries = CandleSeries.Parse($"bx-candle:v2/{perpTargetVenue.Value}/{retaggedPerp.Id.Symbol}/hour/4/last/provider");
        IReadOnlyList<Bar> rawBars = await BinanceHistory.FetchBarsAsync(perpHttp, rawPerp, srcSeries, start, end);
        List<Bar> retaggedBars = new(rawBars.Count);
        foreach (Bar b in rawBars)
        {
            retaggedBars.Add(new Bar(targetSeries, b.Open, b.High, b.Low, b.Close, b.Volume, b.EventTime, b.CreatedTime, b.IsRevision));
        }

        await archive.WriteBarsAsync(retaggedBars);

        IReadOnlyList<FundingRateUpdate> rawFunding = await BinanceHistory.FetchFundingRatesAsync(perpHttp, rawPerp.Id, start, end);
        List<FundingRateUpdate> retaggedFunding = new(rawFunding.Count);
        foreach (FundingRateUpdate f in rawFunding)
        {
            retaggedFunding.Add(new FundingRateUpdate(retaggedPerp.Id, f.Rate, f.NextFundingTime, f.EventTime, f.CreatedTime));
        }

        await archive.WriteFundingRatesAsync(retaggedFunding);
        Console.WriteLine($"  PERP {retaggedPerp.Id}: {retaggedBars.Count} 4h bars ({retaggedBars[0].EventTime.ToDateTimeUtc():yyyy-MM-dd} -> {retaggedBars[^1].EventTime.ToDateTimeUtc():yyyy-MM-dd}), {retaggedFunding.Count} funding rates");
    }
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
