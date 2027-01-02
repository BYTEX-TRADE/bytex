using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Data;

namespace Sireadell.PokerRegret.Tool;

/// <summary>One fill of a saved result. Coin 0 is BTC and 1 is ETH; a stop is told by the type of its order.</summary>
public sealed record SavedFill(long At, int Coin, bool Buy, decimal Quantity, decimal Price, decimal Fee, bool Stop);

/// <summary>The account at one candle time, worked out from the fills.</summary>
public sealed record Point(long At, decimal Equity, decimal BtcShare, decimal EthShare, decimal FeesSoFar);

/// <summary>A saved result and the candles of both coins, replayed without the Engine's own accounting.</summary>
public sealed class Replay
{
    public const string Btc = "bx-candle:v2/BINANCE/BTCUSDT/hour/1/last/provider";
    public const string Eth = "bx-candle:v2/BINANCE/ETHUSDT/hour/1/last/provider";

    public required decimal StartCash { get; init; }

    public required IReadOnlyList<SavedFill> Fills { get; init; }

    public required IReadOnlyList<Point> Points { get; init; }

    /// <summary>Fills whose price lies inside the candle of their coin at their time.</summary>
    public required int FillsInside { get; init; }

    /// <summary>The equity the Engine wrote, by candle time.</summary>
    public required IReadOnlyDictionary<long, decimal> EngineCurve { get; init; }

    public static Replay Load(string resultPath, string catalogPath)
    {
        using JsonDocument result = JsonDocument.Parse(File.ReadAllText(resultPath));
        JsonElement root = result.RootElement;
        long start = root.GetProperty("backtestStart").GetInt64();
        long end = root.GetProperty("backtestEnd").GetInt64();
        decimal cash = 0m;
        foreach (JsonElement entry in root.GetProperty("currencies").EnumerateArray())
        {
            if (entry.GetProperty("currency").GetString() == "USDT")
            {
                cash = Number(entry.GetProperty("startingBalance"));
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
            fills.Add(new SavedFill(
                fill.GetProperty("eventTime").GetInt64(),
                fill.GetProperty("marketKey").GetString()!.Contains("BTCUSDT", StringComparison.Ordinal) ? 0 : 1,
                fill.GetProperty("side").GetString() == "buy",
                Number(fill.GetProperty("lastQty")),
                Number(fill.GetProperty("lastPx")),
                Number(fill.GetProperty("commission")),
                types[fill.GetProperty("clientOrderId").GetString()!] == "stopMarket"));
        }

        Dictionary<long, decimal> curve = [];
        foreach (JsonElement point in root.GetProperty("equityCurves").GetProperty("USDT").EnumerateArray())
        {
            curve[point.GetProperty("timestamp").GetInt64()] = Number(point.GetProperty("equity"));
        }

        (IReadOnlyList<Point> points, int inside) = Walk(cash, fills, ReadBars(catalogPath, Btc, start, end), ReadBars(catalogPath, Eth, start, end));
        return new Replay { StartCash = cash, Fills = fills, Points = points, FillsInside = inside, EngineCurve = curve };
    }

    /// <summary>Applies the fills in time order and values the coins at the last close of each.</summary>
    public static (IReadOnlyList<Point> Points, int FillsInside) Walk(decimal cash, IReadOnlyList<SavedFill> fills, IReadOnlyList<Bar> btc, IReadOnlyList<Bar> eth)
    {
        ArgumentNullException.ThrowIfNull(fills);
        Dictionary<long, Bar>[] candles = [btc.ToDictionary(b => b.EventTime.Value), eth.ToDictionary(b => b.EventTime.Value)];
        decimal[] held = [0m, 0m];
        decimal[] close = [0m, 0m];
        decimal fees = 0m;
        int next = 0;
        int inside = 0;
        List<Point> points = [];
        foreach (long at in candles[0].Keys.Union(candles[1].Keys).Order())
        {
            while (next < fills.Count && fills[next].At <= at)
            {
                SavedFill fill = fills[next++];
                decimal signed = fill.Buy ? fill.Quantity : -fill.Quantity;
                held[fill.Coin] += signed;
                cash -= (signed * fill.Price) + fill.Fee;
                fees += fill.Fee;
                if (candles[fill.Coin].TryGetValue(fill.At, out Bar candle) && fill.Price >= candle.Low.Value && fill.Price <= candle.High.Value)
                {
                    inside++;
                }
            }

            for (int coin = 0; coin < 2; coin++)
            {
                if (candles[coin].TryGetValue(at, out Bar bar))
                {
                    close[coin] = bar.Close.Value;
                }
            }

            decimal equity = cash + (held[0] * close[0]) + (held[1] * close[1]);
            points.Add(new Point(at, equity, held[0] * close[0] / equity, held[1] * close[1] / equity, fees));
        }

        return (points, inside);
    }

    public static IReadOnlyList<Bar> ReadBars(string catalogPath, string candleSeries, long start, long end)
    {
        List<Bar> bars = [];
        IAsyncEnumerator<Bar> stream = new MarketArchive(catalogPath).StreamBarsAsync(CandleSeries.Parse(candleSeries)).GetAsyncEnumerator();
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

        return bars.Count == 0 ? throw new InvalidOperationException($"The catalog has no {candleSeries} candles for this run.") : bars;
    }

    /// <summary>A number the Engine wrote as a number, as text, or as money ("39.99 USDT").</summary>
    private static decimal Number(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? decimal.Parse(value.GetString()!.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture)
        : value.GetDecimal();
}
