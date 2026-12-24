using System.Globalization;
using System.Text.Json;
using Bytex.Core.Model.Data;
using Bytex.Data;

namespace Sireadell.FastKnock.Tool;

public sealed record SavedOrder(string Id, string Market, bool Buy, string Type, decimal Quantity, decimal Price, string Status, long Created, long Last);

public sealed record SavedFill(string OrderId, string Market, bool Buy, decimal Quantity, decimal Price, decimal Fee, long At);

/// <summary>One step of one ladder, rebuilt from orders and fills only.</summary>
public sealed class Lot
{
    public required SavedOrder Order { get; init; }

    public required int Step { get; init; }

    /// <summary>The candle of the first fill. Zero when nothing filled.</summary>
    public long At { get; set; }

    public long Elapsed { get; set; }

    public bool Fast { get; set; }

    /// <summary>A step above it was fast in an earlier candle, so the rule would have cancelled this one.</summary>
    public bool AfterFast { get; set; }

    public decimal Held { get; set; }

    public decimal Cost { get; set; }

    /// <summary>What the sales brought in, after their fees. The buying fee is in <see cref="Cost"/>.</summary>
    public decimal Proceeds { get; set; }

    public bool Closed => At != 0 && Held == 0m;

    public decimal Return => (Proceeds / Cost) - 1m;
}

public sealed record SavedLadder(string Market, long Start, IReadOnlyList<Lot> Lots)
{
    /// <summary>The candle in which the first fast step was seen, or null.</summary>
    public long? FastAt => Lots.Where(l => l.Fast).Select(l => (long?)l.At).Min();
}

/// <summary>A saved result read back without the Engine's accounting and without the strategy's code.</summary>
public sealed class Replay
{
    public const long Minute = 60_000_000_000L;
    private const long Hold = 72 * 60 * Minute;
    private static readonly decimal[] Steps = [0.5m, 1.0m, 1.5m, 2.0m];

    private Replay(JsonElement root)
    {
        Start = root.GetProperty("backtestStart").GetInt64();
        End = root.GetProperty("backtestEnd").GetInt64();
        StartCash = root.GetProperty("currencies").EnumerateArray().Where(c => c.GetProperty("currency").GetString() == "USDT").Select(c => Number(c.GetProperty("startingBalance"))).Single();
        Orders = [.. root.GetProperty("orders").EnumerateArray().Select(o => new SavedOrder(
            Text(o, "clientOrderId"), Text(o, "marketKey"), Text(o, "side") == "buy", Text(o, "type"), Number(o.GetProperty("quantity")),
            o.TryGetProperty("price", out JsonElement price) && price.ValueKind != JsonValueKind.Null ? Number(price) : 0m, Text(o, "status"),
            o.GetProperty("createdTime").GetInt64(), o.GetProperty("tsLast").GetInt64()))];
        Fills = [.. root.GetProperty("fills").EnumerateArray().Select(f => new SavedFill(
            Text(f, "clientOrderId"), Text(f, "marketKey"), Text(f, "side") == "buy", Number(f.GetProperty("lastQty")), Number(f.GetProperty("lastPx")),
            Number(f.GetProperty("commission")), f.GetProperty("eventTime").GetInt64()))];
        foreach (JsonElement point in root.GetProperty("equityCurves").GetProperty("USDT").EnumerateArray())
        {
            Curve.Add((point.GetProperty("timestamp").GetInt64(), Number(point.GetProperty("equity"))));
        }

        Ladders = Build();
        decimal best = StartCash;
        foreach ((_, decimal equity) in Curve)
        {
            best = Math.Max(best, equity);
            Drawdown = Math.Max(Drawdown, 1m - (equity / best));
        }
    }

    public long Start { get; }

    public long End { get; }

    public decimal StartCash { get; }

    public IReadOnlyList<SavedOrder> Orders { get; }

    public IReadOnlyList<SavedFill> Fills { get; }

    public List<(long At, decimal Equity)> Curve { get; } = [];

    public IReadOnlyList<SavedLadder> Ladders { get; }

    public decimal Return => (Curve[^1].Equity / StartCash) - 1m;

    public decimal Drawdown { get; }

    public decimal Ratio => Drawdown == 0m ? 0m : Return / Drawdown;

    public IEnumerable<Lot> Lots => Ladders.SelectMany(l => l.Lots).Where(l => l.At != 0);

    public static Replay Load(string path)
    {
        using FileStream file = File.OpenRead(path);
        using JsonDocument document = JsonDocument.Parse(file);
        return new Replay(document.RootElement);
    }

    public static List<Bar> Candles(string catalog, string market)
    {
        CandleSeries series = CandleSeries.Parse(market.Replace("bx-market:", "bx-candle:", StringComparison.Ordinal) + "/minute/15/last/provider");
        List<Bar> bars = [];
        IAsyncEnumerator<Bar> stream = new MarketArchive(catalog).StreamBarsAsync(series).GetAsyncEnumerator();
        while (stream.MoveNextAsync().AsTask().GetAwaiter().GetResult())
        {
            bars.Add(stream.Current);
        }

        stream.DisposeAsync().AsTask().GetAwaiter().GetResult();
        return bars;
    }

    /// <summary>7 days x gap squared / 3.8415, compared without dividing.</summary>
    private static bool IsFast(long elapsed, decimal gap) => elapsed * 3.8415m <= 7m * 24m * 60m * Minute * gap * gap;

    private List<SavedLadder> Build()
    {
        List<SavedLadder> ladders = [];
        foreach (IGrouping<(string Market, long Created), SavedOrder> group in Orders.Where(o => o.Buy).GroupBy(o => (o.Market, o.Created)))
        {
            List<Lot> lots = [.. group.OrderByDescending(o => o.Price).Select((o, i) => new Lot { Order = o, Step = i })];
            if (lots.Count != Steps.Length)
            {
                throw new InvalidOperationException($"A ladder of {lots.Count} steps at {group.Key}.");
            }

            ladders.Add(new SavedLadder(group.Key.Market, group.Key.Created, lots));
        }

        ladders.Sort((a, b) => a.Start.CompareTo(b.Start));
        Dictionary<string, Lot> byOrder = ladders.SelectMany(l => l.Lots).ToDictionary(l => l.Order.Id, StringComparer.Ordinal);
        Dictionary<string, string> types = Orders.ToDictionary(o => o.Id, o => o.Type, StringComparer.Ordinal);
        Dictionary<string, List<Lot>> open = new(StringComparer.Ordinal);
        foreach (SavedFill fill in Fills)
        {
            if (!open.TryGetValue(fill.Market, out List<Lot>? held))
            {
                open[fill.Market] = held = [];
            }

            if (fill.Buy)
            {
                Lot lot = byOrder[fill.OrderId];
                if (lot.At == 0)
                {
                    lot.At = fill.At;
                    held.Add(lot);
                }

                lot.Held += fill.Quantity;
                lot.Cost += (fill.Quantity * fill.Price) + fill.Fee;
                continue;
            }

            // A timed sale empties the lots that are due, a stop the ones that are not; within each, the nearest step first.
            bool timed = types[fill.OrderId] != "stopMarket";
            decimal left = fill.Quantity;
            foreach (Lot lot in held.OrderBy(l => (fill.At > l.At + Hold) == timed ? 0 : 1).ThenBy(l => l.Step).ToList())
            {
                decimal part = Math.Min(left, lot.Held);
                lot.Held -= part;
                lot.Proceeds += part * (fill.Price - (fill.Fee / fill.Quantity));
                left -= part;
            }

            if (left != 0m)
            {
                throw new InvalidOperationException($"A sale of more than was held at {fill.At}.");
            }

            held.RemoveAll(l => l.Held == 0m);
        }

        foreach (SavedLadder ladder in ladders)
        {
            long before = ladder.Start;
            decimal step = 0m;
            foreach (Lot lot in ladder.Lots.Where(l => l.At != 0))
            {
                lot.Elapsed = lot.At - before;
                lot.Fast = IsFast(lot.Elapsed, Steps[lot.Step] - step);
                before = lot.At;
                step = Steps[lot.Step];
            }

            foreach (Lot lot in ladder.Lots)
            {
                lot.AfterFast = lot.At != 0 && ladder.FastAt < lot.At;
            }
        }

        return ladders;
    }

    private static string Text(JsonElement e, string name) => e.GetProperty(name).GetString()!;

    /// <summary>A number the Engine wrote as a number, as text, or as money ("39.99 USDT").</summary>
    private static decimal Number(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? decimal.Parse(value.GetString()!.Split(' ')[0], NumberStyles.Float, CultureInfo.InvariantCulture)
        : value.GetDecimal();
}
