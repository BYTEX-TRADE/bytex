using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace DepthWedge.Tests;

internal readonly record struct Level(decimal Price, decimal Size);

/// <summary>One synthetic book for the model: time in nanoseconds and its two ladders, best first.</summary>
internal sealed record Ladder(long Time, Level[] Bids, Level[] Asks)
{
    public OrderBook ToBook()
    {
        var book = new OrderBook(W.Id, BookType.L2);
        book.Apply(W.Depth(new Bytex.Core.Model.Primitives.UnixNanos(Time),
            Bids.Select(l => (l.Price, l.Size)), Asks.Select(l => (l.Price, l.Size))));
        return book;
    }

    public static Ladder Simple(long time, decimal mid, decimal bidSize, decimal askSize, int levels = 3) => new(time,
        [.. Enumerable.Range(0, levels).Select(i => new Level(mid - 0.1m - 0.1m * i, bidSize))],
        [.. Enumerable.Range(0, levels).Select(i => new Level(mid + 0.1m + 0.1m * i, askSize))]);

    /// <summary>Reflects prices around 20000 and swaps the sides.</summary>
    public Ladder Mirror() => new(Time, [.. Asks.Select(l => l with { Price = 20_000m - l.Price })],
        [.. Bids.Select(l => l with { Price = 20_000m - l.Price })]);

    /// <summary>A seeded random walk of ragged ladders, 30 s apart.</summary>
    public static List<Ladder> Random(int seed, int count, int levels = 25, long start = W.Base)
    {
        var random = new Random(seed);
        List<Ladder> list = [];
        decimal bid = 10_000m;
        int drift = 1;
        for (int k = 0; k < count; k++)
        {
            if (random.Next(40) == 0)
            {
                drift = -drift;
            }

            bid += 0.1m * (random.Next(-20, 21) + 8 * drift);
            decimal ask = bid + 0.1m * random.Next(1, 4);
            int bids = random.Next(10) == 0 ? random.Next(1, levels + 1) : levels;
            int asks = random.Next(10) == 0 ? random.Next(1, levels + 1) : levels;
            list.Add(new Ladder(start + k * 30 * W.Second,
                [.. Enumerable.Range(0, bids).Select(i => new Level(bid - 0.1m * i, random.Next(1, 200) * 0.01m * (drift > 0 ? 2 : 1)))],
                [.. Enumerable.Range(0, asks).Select(i => new Level(ask + 0.1m * i, random.Next(1, 200) * 0.01m * (drift < 0 ? 2 : 1)))]));
        }

        return list;
    }
}

/// <summary>Straightforward re-implementation of the locked formulas, recomputing everything from the whole segment.</summary>
internal sealed class Reference(int depth, int window, int horizon, decimal gate, bool invert = false)
{
    private const long Day = 86_400 * W.Second;
    private readonly List<(long Time, Level[] Bids, Level[] Asks)> _segment = [];
    private readonly List<decimal?> _wedge = [];
    private readonly List<decimal?> _ofi = [];
    private readonly List<decimal?> _mid = [];
    private readonly List<decimal?> _move = [];

    public decimal? LastWedge => _wedge[^1];

    public decimal? LastOfi => _ofi[^1];

    public int OnBook(Ladder book)
    {
        if (_segment.Count > 0 && (book.Time - _segment[^1].Time > 120 * W.Second
            || (book.Time - 1) / Day != (_segment[^1].Time - 1) / Day))
        {
            _segment.Clear();
            _wedge.Clear();
            _ofi.Clear();
            _mid.Clear();
            _move.Clear();
        }

        int n = Math.Min(depth, Math.Min(book.Bids.Length, book.Asks.Length));
        Level[] bids = [.. book.Bids.Take(n)];
        Level[] asks = [.. book.Asks.Take(n)];
        decimal? mid = n > 0 ? (bids[0].Price + asks[0].Price) / 2m : null;

        decimal numerator = 0m;
        decimal denominator = 0m;
        for (int l = 0; l < n; l++)
        {
            decimal weight = 1m / (1m + l);
            numerator += weight * (asks[l].Price * bids[l].Size + bids[l].Price * asks[l].Size);
            denominator += weight * (bids[l].Size + asks[l].Size);
        }

        decimal flow = 0m;
        if (_segment.Count > 0)
        {
            (_, Level[] pb, Level[] pa) = _segment[^1];
            for (int l = 0; l < Math.Min(n, pb.Length); l++)
            {
                decimal e = 0m;
                if (bids[l].Price >= pb[l].Price) { e += bids[l].Size; }
                if (bids[l].Price <= pb[l].Price) { e -= pb[l].Size; }
                if (asks[l].Price <= pa[l].Price) { e -= asks[l].Size; }
                if (asks[l].Price >= pa[l].Price) { e += pa[l].Size; }
                flow += e / (1m + l);
            }
        }

        _segment.Add((book.Time, bids, asks));
        _wedge.Add(mid is { } m && denominator > 0m ? numerator / denominator - m : null);
        _ofi.Add(flow);
        _mid.Add(mid);
        int i = _mid.Count - 1;
        _move.Add(i >= horizon && _mid[i] is { } now && _mid[i - horizon] is { } then ? Math.Abs(now - then) / now * 10_000m : null);

        List<decimal> wedges = Last(_wedge, window);
        List<decimal> flows = Last(_ofi, window);
        List<decimal> moves = Last(_move, horizon);
        if (wedges.Count < window || flows.Count < window || moves.Count < 30 || moves.Average() < gate)
        {
            return 0;
        }

        int w = Sign(wedges.Sum());
        int o = Sign(flows.Sum());
        int signal = w > 0 && o > 0 ? 1 : w < 0 && o < 0 ? -1 : 0;
        return invert ? -signal : signal;
    }

    private static int Sign(decimal x) => x > 0.000000000001m ? 1 : x < -0.000000000001m ? -1 : 0;

    private static List<decimal> Last(List<decimal?> values, int n) =>
        [.. values.Skip(Math.Max(0, values.Count - n)).Where(v => v.HasValue).Select(v => v!.Value)];
}
