using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Data;

namespace Sireadell.OverdueTrade.Tool;

/// <summary>One fill of a saved result. The reason comes from the type of the order it filled.</summary>
public sealed record SavedFill(long At, bool Buy, decimal Quantity, decimal Price, decimal Fee, string Reason);

/// <summary>One round trip rebuilt from fills. The exit fields are null while it is open at the end of the run.</summary>
public sealed record RoundTrip(long EntryAt, decimal EntryPrice, long? ExitAt, decimal? ExitPrice, string? Reason);

/// <summary>A saved result and the candles it ran over, read back without the Engine's own accounting.</summary>
public sealed class Replay
{
    private Replay(string path, JsonElement root, IReadOnlyList<Bar> bars)
    {
        Path = path;
        Bars = bars;
        foreach (JsonElement entry in root.GetProperty("currencies").EnumerateArray())
        {
            if (entry.GetProperty("currency").GetString() == "USDT")
            {
                StartCash = Number(entry.GetProperty("startingBalance"));
            }
        }

        Dictionary<string, string> types = new(StringComparer.Ordinal);
        foreach (JsonElement order in root.GetProperty("orders").EnumerateArray())
        {
            types[order.GetProperty("clientOrderId").GetString()!] = order.GetProperty("type").GetString()!;
        }

        List<SavedFill> fills = [];
        foreach (JsonElement fill in root.GetProperty("fills").EnumerateArray())
        {
            bool buy = fill.GetProperty("side").GetString() == "buy";
            string type = types[fill.GetProperty("clientOrderId").GetString()!];
            fills.Add(new SavedFill(
                fill.GetProperty("eventTime").GetInt64(),
                buy,
                Number(fill.GetProperty("lastQty")),
                Number(fill.GetProperty("lastPx")),
                Number(fill.GetProperty("commission")),
                buy ? "entry" : type switch { "stopMarket" => "stop", "limit" => "target", _ => "clock" }));
        }

        Fills = fills;
        Trips = RoundTrips(fills);

        Dictionary<long, decimal> curve = [];
        foreach (JsonElement point in root.GetProperty("equityCurves").GetProperty("USDT").EnumerateArray())
        {
            curve[point.GetProperty("timestamp").GetInt64()] = Number(point.GetProperty("equity"));
        }

        EngineCurve = curve;
    }

    public string Path { get; }

    public IReadOnlyList<Bar> Bars { get; }

    public decimal StartCash { get; }

    public IReadOnlyList<SavedFill> Fills { get; }

    public IReadOnlyList<RoundTrip> Trips { get; }

    /// <summary>The equity the Engine wrote, by candle time.</summary>
    public IReadOnlyDictionary<long, decimal> EngineCurve { get; }

    public static Replay Load(string resultPath, string catalogPath, string candleSeries)
    {
        using JsonDocument result = JsonDocument.Parse(File.ReadAllText(resultPath));
        JsonElement root = result.RootElement;
        long start = root.GetProperty("backtestStart").GetInt64();
        long end = root.GetProperty("backtestEnd").GetInt64();
        CandleSeries series = CandleSeries.Parse(candleSeries);
        List<Bar> bars = [];
        IAsyncEnumerator<Bar> stream = new MarketArchive(catalogPath).StreamBarsAsync(series).GetAsyncEnumerator();
        try
        {
            while (stream.MoveNextAsync().AsTask().GetAwaiter().GetResult())
            {
                long at = stream.Current.EventTime.Value;
                if (at >= start && at <= end)
                {
                    bars.Add(stream.Current);
                }
            }
        }
        finally
        {
            stream.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        return bars.Count == 0
            ? throw new InvalidOperationException($"The catalog has no {candleSeries} candles inside the period of {resultPath}.")
            : new Replay(resultPath, root, bars);
    }

    /// <summary>Joins fills into round trips: from the first buy out of flat to the sale that brings the coin back to zero.</summary>
    public static IReadOnlyList<RoundTrip> RoundTrips(IReadOnlyList<SavedFill> fills)
    {
        ArgumentNullException.ThrowIfNull(fills);
        List<RoundTrip> trips = [];
        decimal held = 0m;
        decimal bought = 0m;
        decimal cost = 0m;
        decimal sold = 0m;
        decimal proceeds = 0m;
        long entryAt = 0;
        foreach (SavedFill fill in fills)
        {
            if (fill.Buy)
            {
                if (held == 0m)
                {
                    entryAt = fill.At;
                    bought = cost = sold = proceeds = 0m;
                }

                held += fill.Quantity;
                bought += fill.Quantity;
                cost += fill.Quantity * fill.Price;
                continue;
            }

            held -= fill.Quantity;
            sold += fill.Quantity;
            proceeds += fill.Quantity * fill.Price;
            if (held == 0m)
            {
                trips.Add(new RoundTrip(entryAt, cost / bought, fill.At, proceeds / sold, fill.Reason));
            }
        }

        if (held > 0m)
        {
            trips.Add(new RoundTrip(entryAt, cost / bought, null, null, null));
        }

        return trips;
    }

    /// <summary>A number the Engine wrote as a number, as text, or as money ("39.99 USDT").</summary>
    private static decimal Number(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? decimal.Parse(value.GetString()!.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture)
        : value.GetDecimal();
}
