using System.Text.Json;
using Bytex.Core.Model.Data;

namespace DepthWedge;

/// <summary>
/// The signal: persistence of the depth-weighted microprice wedge and of multi-level order flow imbalance, gated by
/// the size of recent moves. Reads books only; forgets everything on a new UTC day or a gap above 120 s.
/// </summary>
internal sealed class DepthWedgeModel(DepthWedgeConfig config)
{
    private const long Second = 1_000_000_000L;
    private const long Day = 86_400 * Second;
    private const long MaxGap = 120 * Second;
    private const int MinMoves = 30;

    // Least common multiple of 1..25: the weights 1/(1+L) become exact integers. A common factor changes no result.
    private const long WeightScale = 26_771_144_400L;

    private readonly int _window = config.WindowMinutes * 2;
    private readonly int _horizon = config.HorizonMinutes * 2;
    private State _state = new();

    /// <summary>Takes the next book and returns -1, 0 or +1.</summary>
    public int OnBook(OrderBook book)
    {
        long time = book.TsLast.Value;

        // The book stamped 24:00:00 closes its day.
        if (_state.Time > 0 && (time - _state.Time > MaxGap || (time - 1) / Day != (_state.Time - 1) / Day))
        {
            Reset();
        }

        _state.Time = time;
        Rung[] rungs = Read(book);
        decimal? mid = rungs.Length > 0 ? (rungs[0].Bid + rungs[0].Ask) / 2m : null;
        Push(_state.Wedge, Wedge(rungs, mid), _window);
        Push(_state.Ofi, Ofi(rungs, _state.Previous), _window);
        _state.Previous = rungs;

        // The lag is counted in books: mid now against mid _horizon books ago.
        Push(_state.Mids, mid, _horizon + 1);
        decimal? then = _state.Mids.Count > _horizon ? _state.Mids.Peek() : null;
        Push(_state.Moves, mid is { } now && then is { } before ? Math.Abs(now - before) * 10_000m / now : null, _horizon);

        // Sums are redone on every book: add-and-subtract running sums of rounded quotients would drift.
        (decimal wedge, int wedges) = Sum(_state.Wedge);
        (decimal flow, int flows) = Sum(_state.Ofi);
        (decimal moves, int count) = Sum(_state.Moves);
        if (wedges < _window || flows < _window || count < MinMoves || moves < config.GateBps * count)
        {
            return 0;
        }

        // Persistence is sum / sum of absolute values: the denominator is positive, so only the sign matters.
        int signal = wedge > 0m && flow > 0m ? 1 : wedge < 0m && flow < 0m ? -1 : 0;
        return config.InvertSignal ? -signal : signal;
    }

    public void Reset() => _state = new State();

    public byte[] Save() => JsonSerializer.SerializeToUtf8Bytes(_state);

    public void Load(byte[] state) => _state = JsonSerializer.Deserialize<State>(state) ?? new State();

    /// <summary>The top levels present on both sides, copied because the book is updated in place.</summary>
    private Rung[] Read(OrderBook book)
    {
        var bids = book.Bids(config.DepthLevels).ToList();
        var asks = book.Asks(config.DepthLevels).ToList();
        var rungs = new Rung[Math.Min(config.DepthLevels, Math.Min(bids.Count, asks.Count))];
        for (int i = 0; i < rungs.Length; i++)
        {
            rungs[i] = new Rung(bids[i].Price.Value, bids[i].Size.Value, asks[i].Price.Value, asks[i].Size.Value);
        }

        return rungs;
    }

    /// <summary>Weighted microprice minus mid; null when there is nothing to weigh.</summary>
    private static decimal? Wedge(Rung[] rungs, decimal? mid)
    {
        if (mid is not { } m)
        {
            return null;
        }

        decimal sum = 0m;
        decimal size = 0m;
        for (int i = 0; i < rungs.Length; i++)
        {
            Rung r = rungs[i];
            long weight = WeightScale / (i + 1);
            sum += weight * ((r.Ask - m) * r.BidSize + (r.Bid - m) * r.AskSize);
            size += weight * (r.BidSize + r.AskSize);
        }

        return size > 0m ? sum / size : null;
    }

    /// <summary>Weighted Cont-Kukanov-Stoikov order flow imbalance by price comparison, over levels seen on both books.</summary>
    private static decimal Ofi(Rung[] now, Rung[] before)
    {
        decimal sum = 0m;
        for (int i = 0; i < Math.Min(now.Length, before.Length); i++)
        {
            Rung c = now[i];
            Rung p = before[i];
            decimal flow = (c.Bid >= p.Bid ? c.BidSize : 0m) - (c.Bid <= p.Bid ? p.BidSize : 0m)
                - (c.Ask <= p.Ask ? c.AskSize : 0m) + (c.Ask >= p.Ask ? p.AskSize : 0m);
            sum += WeightScale / (i + 1) * flow;
        }

        return sum;
    }

    private static void Push(Queue<decimal?> ring, decimal? value, int capacity)
    {
        ring.Enqueue(value);
        if (ring.Count > capacity)
        {
            ring.Dequeue();
        }
    }

    private static (decimal Sum, int Count) Sum(Queue<decimal?> ring)
    {
        decimal sum = 0m;
        int count = 0;
        foreach (decimal? value in ring)
        {
            if (value is { } v)
            {
                sum += v;
                count++;
            }
        }

        return (sum, count);
    }

    private readonly record struct Rung(decimal Bid, decimal BidSize, decimal Ask, decimal AskSize);

    /// <summary>Everything the model remembers.</summary>
    private sealed class State
    {
        public long Time { get; set; }

        public Rung[] Previous { get; set; } = [];

        public Queue<decimal?> Wedge { get; set; } = new();

        public Queue<decimal?> Ofi { get; set; } = new();

        public Queue<decimal?> Mids { get; set; } = new();

        public Queue<decimal?> Moves { get; set; } = new();
    }
}
