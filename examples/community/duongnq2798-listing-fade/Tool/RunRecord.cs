using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;
using Bytex.Data;

namespace ListingFade.Tool;

public sealed record Fill(string OrderId, string Market, decimal SignedQuantity, decimal Price, decimal Commission, long Time);

public sealed record FundingRow(string Market, decimal Rate, decimal Quantity, decimal Amount, long Time);

public sealed record StopOrder(string OrderId, string Market, decimal Quantity, decimal Trigger, long Created);

/// <summary>A run configuration, the market data it points at, and the raw rows of the result it produced.</summary>
public sealed class RunRecord
{
    public required string RunId { get; init; }

    public required decimal StartingBalance { get; init; }

    public required decimal EndingBalance { get; init; }

    public required decimal ReportedDrawdownPercent { get; init; }

    public required decimal ReportedSharpe { get; init; }

    public required decimal TakerFee { get; init; }

    public required ListingFadeConfig Strategy { get; init; }

    /// <summary>Execution order, as the engine wrote them.</summary>
    public required IReadOnlyList<Fill> Fills { get; init; }

    public required IReadOnlyList<FundingRow> Funding { get; init; }

    public required IReadOnlyList<StopOrder> Stops { get; init; }

    /// <summary>Why each short ended: the tag of the order that closed it, or <c>market</c> when the engine's own limit did.</summary>
    public required IReadOnlyDictionary<string, string> Exits { get; init; }

    public required IReadOnlyList<(long Time, decimal Equity)> Equity { get; init; }

    public required IReadOnlyDictionary<string, SortedList<long, Bar>> Candles { get; init; }

    public required IReadOnlyDictionary<string, IReadOnlyList<(long Time, decimal Rate)>> Rates { get; init; }

    public string Hedge => Strategy.HedgeMarketKey.ToString();

    public static async Task<RunRecord> LoadAsync(string configPath, string resultPath)
    {
        using JsonDocument config = JsonDocument.Parse(await File.ReadAllTextAsync(configPath));
        using JsonDocument result = JsonDocument.Parse(await File.ReadAllTextAsync(resultPath));
        JsonElement run = result.RootElement;
        JsonElement currency = run.GetProperty("currencies").EnumerateArray().Single();
        string expected = config.RootElement.GetProperty("engine").GetProperty("runId").GetString()!;
        if (Text(run, "runId") != expected)
        {
            throw new InvalidDataException($"{resultPath} is run '{Text(run, "runId")}', {configPath} describes '{expected}'.");
        }

        Dictionary<string, SortedList<long, Bar>> candles = new(StringComparer.Ordinal);
        Dictionary<string, IReadOnlyList<(long, decimal)>> rates = new(StringComparer.Ordinal);
        foreach (JsonElement entry in config.RootElement.GetProperty("data").EnumerateArray())
        {
            MarketArchive archive = new(Text(entry, "catalogPath"));
            if (Text(entry, "dataKind") == "bars")
            {
                CandleSeries series = CandleSeries.Parse(Text(entry, "candleSeries"));
                IReadOnlyList<Bar> bars = await archive.BarsAsync(series);
                if (bars.Count == 0)
                {
                    throw new InvalidDataException($"No candles of {series.MarketKey.Symbol} in {Text(entry, "catalogPath")}. The catalog is missing or damaged: delete that directory and run prepare again.");
                }

                candles[series.MarketKey.ToString()] = new SortedList<long, Bar>(bars.ToDictionary(b => b.EventTime.Value));
            }
            else
            {
                MarketKey key = MarketKey.Parse(Text(entry, "marketKey"));
                rates[key.ToString()] = (await archive.FundingRatesAsync(key)).Select(f => (f.EventTime.Value, f.Rate)).ToList();
            }
        }

        JsonElement payload = config.RootElement.GetProperty("strategies")[0].GetProperty("payload");
        return new RunRecord
        {
            RunId = expected,
            StartingBalance = currency.GetProperty("startingBalance").GetDecimal(),
            EndingBalance = currency.GetProperty("endingBalance").GetDecimal(),
            ReportedDrawdownPercent = currency.GetProperty("maxDrawdownPercent").GetDecimal(),
            ReportedSharpe = currency.GetProperty("sharpeRatio").GetDecimal(),
            TakerFee = config.RootElement.GetProperty("venues")[0].GetProperty("fees").GetProperty("taker").GetDecimal(),
            Strategy = new ListingFadeConfig
            {
                HedgeMarketKey = MarketKey.Parse(Text(payload, "hedgeMarketKey")),
                WaitDays = payload.GetProperty("waitDays").GetInt32(),
                HoldDays = payload.GetProperty("holdDays").GetInt32(),
                StopFraction = payload.GetProperty("stopFraction").GetDecimal(),
                RiskPerName = payload.GetProperty("riskPerName").GetDecimal(),
                MaxNames = payload.GetProperty("maxNames").GetInt32(),
                MaxGrossExposure = payload.GetProperty("maxGrossExposure").GetDecimal(),
                HedgeRatio = payload.GetProperty("hedgeRatio").GetDecimal(),
            },
            Fills = run.GetProperty("fills").EnumerateArray().Select(f => new Fill(
                Text(f, "clientOrderId"), Text(f, "marketKey"), Number(f, "lastQty") * (Text(f, "side") == "buy" ? 1m : -1m), Number(f, "lastPx"), Number(f, "commission"), f.GetProperty("eventTime").GetInt64())).ToList(),
            Funding = run.GetProperty("funding").EnumerateArray().Select(f => new FundingRow(
                Text(f, "marketKey"), f.GetProperty("rate").GetDecimal(), f.GetProperty("quantity").GetDecimal(), f.GetProperty("amount").GetDecimal(), f.GetProperty("timestamp").GetInt64())).ToList(),
            Stops = run.GetProperty("orders").EnumerateArray().Where(o => Text(o, "type") == "stopMarket").Select(o => new StopOrder(
                Text(o, "clientOrderId"), Text(o, "marketKey"), Number(o, "quantity"), Number(o, "triggerPrice"), o.GetProperty("createdTime").GetInt64())).ToList(),
            Exits = run.GetProperty("positions").EnumerateArray().Where(p => Text(p, "marketKey") != Text(payload, "hedgeMarketKey")).ToDictionary(p => Text(p, "marketKey"), p => Text(p, "exitReason"), StringComparer.Ordinal),
            Equity = run.GetProperty("equityCurves").GetProperty("USDT").EnumerateArray().Select(p => (p.GetProperty("timestamp").GetInt64(), p.GetProperty("equity").GetDecimal())).ToList(),
            Candles = candles,
            Rates = rates,
        };
    }

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()!;

    /// <summary>Quantities, prices and money are written as text; money carries its currency after a space.</summary>
    private static decimal Number(JsonElement element, string name) =>
        decimal.Parse(Text(element, name).Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture);
}

/// <summary>One short from entry to exit, with the hedge that its own notional asked for.</summary>
public sealed record Trade(string Market, long EntryTime, long ExitTime, string Exit, decimal Notional, decimal ExitNotional, decimal ShortPnl, decimal HedgePnl, decimal Funding, decimal Fees)
{
    public decimal Net => ShortPnl + HedgePnl + Funding - Fees;

    public double NetPercent => (double)(100m * Net / Notional);

    /// <summary>The listing the trade stands for, whichever contract was sold.</summary>
    public string Listing => Bytex.Core.Model.Identifiers.MarketKey.Parse(Market).Symbol.Value.Replace("-PERP", string.Empty, StringComparison.Ordinal).Split('.')[0];

    public string EntryMonth => new UnixNanos(EntryTime).ToDateTimeOffset().ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>
    /// Rebuilds the trades from fills, candles and published rates. The hedge of one trade is marked at the hedge
    /// contract's closes, because the hedge itself is traded netted across all open shorts.
    /// </summary>
    public static IReadOnlyList<Trade> From(RunRecord run)
    {
        SortedList<long, Bar> hedge = run.Candles[run.Hedge];
        List<Trade> trades = [];
        foreach (IGrouping<string, Fill> group in run.Fills.Where(f => f.Market != run.Hedge).GroupBy(f => f.Market))
        {
            List<Fill> sells = group.Where(f => f.SignedQuantity < 0m).ToList();
            List<Fill> buys = group.Where(f => f.SignedQuantity > 0m).ToList();
            if (buys.Count == 0)
            {
                throw new InvalidDataException($"{group.Key} was never bought back.");
            }

            long entry = sells[0].Time;
            long exit = buys[^1].Time;
            decimal sold = -sells.Sum(f => f.SignedQuantity * f.Price);
            decimal bought = buys.Sum(f => f.SignedQuantity * f.Price);
            decimal hedgeQuantity = run.Strategy.HedgeRatio * sold / hedge[entry].Close.Value;
            decimal funding = -run.Rates[run.Hedge].Where(r => r.Time > entry && r.Time <= exit).Sum(r => hedgeQuantity * LastClose(hedge, r.Time - 1) * r.Rate)
                + run.Funding.Where(f => f.Market == group.Key).Sum(f => f.Amount);
            decimal fees = group.Sum(f => f.Commission) + (run.TakerFee * hedgeQuantity * (hedge[entry].Close.Value + hedge[exit].Close.Value));
            trades.Add(new Trade(group.Key, entry, exit, run.Exits[group.Key], sold, bought, sold - bought, hedgeQuantity * (hedge[exit].Close.Value - hedge[entry].Close.Value), funding, fees));
        }

        return trades.OrderBy(t => t.EntryTime).ThenBy(t => t.Market, StringComparer.Ordinal).ToList();
    }

    /// <summary>The close of the last candle that had closed by <paramref name="time"/>.</summary>
    public static decimal LastClose(SortedList<long, Bar> candles, long time) => candles.GetValueAtIndex(IndexBefore(candles, time + 1)).Close.Value;

    /// <summary>Position of the last candle that closed strictly before <paramref name="time"/>, or -1.</summary>
    public static int IndexBefore(SortedList<long, Bar> candles, long time)
    {
        int low = 0;
        int high = candles.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (candles.GetKeyAtIndex(middle) < time)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low - 1;
    }
}
