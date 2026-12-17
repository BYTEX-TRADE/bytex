using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Primitives;

namespace Bytex.Core.Model.Data;

/// <summary>
/// A mutable limit order book maintained by applying deltas or snapshots.
/// Supports L1 (top of book), L2 (price levels), and L3 (individual orders) representations.
/// </summary>
public sealed class OrderBook
{
    private readonly SortedDictionary<decimal, Level> _bids = new(Comparer<decimal>.Create((a, b) => b.CompareTo(a)));
    private readonly SortedDictionary<decimal, Level> _asks = new();
    private readonly Dictionary<ulong, (OrderSide Side, decimal Price)> _orderIndex = new();

    public OrderBook(MarketKey marketKey, BookType bookType)
    {
        MarketKey = marketKey;
        BookType = bookType;
    }

    public MarketKey MarketKey { get; }

    public BookType BookType { get; }

    public ulong Sequence { get; private set; }

    public UnixNanos TsLast { get; private set; }

    public int UpdateCount { get; private set; }

    public Price? BestBidPrice => _bids.Count == 0 ? null : _bids.First().Value.Price;

    public Price? BestAskPrice => _asks.Count == 0 ? null : _asks.First().Value.Price;

    public Quantity? BestBidSize => _bids.Count == 0 ? null : _bids.First().Value.Size;

    public Quantity? BestAskSize => _asks.Count == 0 ? null : _asks.First().Value.Size;

    public decimal? Spread => BestBidPrice is { } bid && BestAskPrice is { } ask ? ask.Value - bid.Value : null;

    public decimal? MidPrice => BestBidPrice is { } bid && BestAskPrice is { } ask ? (ask.Value + bid.Value) / 2m : null;

    public int BidLevelCount => _bids.Count;

    public int AskLevelCount => _asks.Count;

    public IEnumerable<BookLevel> Bids(int depth = int.MaxValue) => _bids.Values.Take(depth).Select(l => new BookLevel(l.Price, l.Size, l.Count));

    public IEnumerable<BookLevel> Asks(int depth = int.MaxValue) => _asks.Values.Take(depth).Select(l => new BookLevel(l.Price, l.Size, l.Count));

    /// <summary>How much is resting at exactly that price on that side, or zero where nobody is quoting it.</summary>
    public decimal SizeAt(OrderSide side, decimal price) =>
        SideOf(side).TryGetValue(price, out Level? level) ? level.Size.Value : 0m;

    private void EnsureMarket(MarketKey marketKey, string paramName)
    {
        if (marketKey != MarketKey)
        {
            throw new ArgumentException($"Update for {marketKey} does not match order book {MarketKey}.", paramName);
        }
    }

    public void Apply(OrderBookDelta delta)
    {
        EnsureMarket(delta.MarketKey, nameof(delta));
        ApplyDelta(delta);
    }

    private void ApplyDelta(OrderBookDelta delta)
    {
        switch (delta.Action)
        {
            case BookAction.Clear:
                Clear();
                break;
            case BookAction.Add:
                Add(delta.Order);
                break;
            case BookAction.Update:
                Update(delta.Order);
                break;
            case BookAction.Delete:
                Delete(delta.Order);
                break;
        }

        Sequence = delta.Sequence;
        TsLast = delta.EventTime;
        UpdateCount++;
    }

    public void Apply(OrderBookDeltas deltas)
    {
        ArgumentNullException.ThrowIfNull(deltas);
        EnsureMarket(deltas.MarketKey, nameof(deltas));

        ValidateBatchMarkets(deltas, nameof(deltas));

        foreach (OrderBookDelta delta in deltas.Deltas)
        {
            ApplyDelta(delta);
        }
    }

    // Validate every member before a leading Clear can erase a book, including on the per-delta service path.
    internal static void ValidateBatchMarkets(OrderBookDeltas deltas, string paramName)
    {
        foreach (OrderBookDelta delta in deltas.Deltas)
        {
            if (delta.MarketKey != deltas.MarketKey)
            {
                throw new ArgumentException($"Delta for {delta.MarketKey} does not match batch market {deltas.MarketKey}.", paramName);
            }
        }
    }

    public void Apply(OrderBookDepth depth)
    {
        ArgumentNullException.ThrowIfNull(depth);
        EnsureMarket(depth.MarketKey, nameof(depth));
        Clear();
        ulong id = 1;

        // An L1 book holds one level a side, and that level is the best one. Adding every level of a multi-level depth
        // left whichever arrived last, because each add clears the side first: a book quoting the worst of each side.
        IEnumerable<BookLevel> bids = BookType == BookType.L1 ? Best(depth.Bids, best: true) : depth.Bids;
        IEnumerable<BookLevel> asks = BookType == BookType.L1 ? Best(depth.Asks, best: false) : depth.Asks;

        foreach (BookLevel level in bids)
        {
            Add(new BookOrder(OrderSide.Buy, level.Price, level.Size, id++));
        }

        foreach (BookLevel level in asks)
        {
            Add(new BookOrder(OrderSide.Sell, level.Price, level.Size, id++));
        }

        Sequence = depth.Sequence;
        TsLast = depth.EventTime;
        UpdateCount++;
    }

    /// <summary>
    /// Updates an L1 book from a quote.
    /// </summary>
    public void Apply(QuoteTick quote)
    {
        EnsureMarket(quote.MarketKey, nameof(quote));
        Clear();
        Add(new BookOrder(OrderSide.Buy, quote.Bid, quote.BidSize, 1));
        Add(new BookOrder(OrderSide.Sell, quote.Ask, quote.AskSize, 2));
        TsLast = quote.EventTime;
        UpdateCount++;
    }

    public void Clear()
    {
        _bids.Clear();
        _asks.Clear();
        _orderIndex.Clear();
    }

    private void Add(BookOrder order)
    {
        if (order.Size.IsZero)
        {
            Delete(order);
            return;
        }

        SortedDictionary<decimal, Level> side = SideOf(order.Side);
        if (BookType == BookType.L1)
        {
            side.Clear();
            _orderIndex.Clear();
        }

        if (!side.TryGetValue(order.Price.Value, out Level? level))
        {
            level = new Level(order.Price);
            side[order.Price.Value] = level;
        }

        if (BookType == BookType.L3)
        {
            level.Orders[order.OrderId] = order.Size;
            _orderIndex[order.OrderId] = (order.Side, order.Price.Value);
            level.Recompute();
        }
        else
        {
            level.Set(order.Size);
        }
    }

    private void Update(BookOrder order)
    {
        if (order.Size.IsZero)
        {
            Delete(order);
            return;
        }

        if (BookType == BookType.L3 && _orderIndex.TryGetValue(order.OrderId, out (OrderSide Side, decimal Price) existing) && existing.Price != order.Price.Value)
        {
            Delete(new BookOrder(existing.Side, new Price(existing.Price, order.Price.Precision), order.Size, order.OrderId));
        }

        Add(order);
    }

    private void Delete(BookOrder order)
    {
        SortedDictionary<decimal, Level> side = SideOf(order.Side);
        if (BookType == BookType.L3)
        {
            if (_orderIndex.TryGetValue(order.OrderId, out (OrderSide Side, decimal Price) existing) && side.TryGetValue(existing.Price, out Level? l3))
            {
                l3.Orders.Remove(order.OrderId);
                _orderIndex.Remove(order.OrderId);
                l3.Recompute();
                if (l3.Orders.Count == 0)
                {
                    side.Remove(existing.Price);
                }
            }

            return;
        }

        side.Remove(order.Price.Value);
    }

    private SortedDictionary<decimal, Level> SideOf(OrderSide side) => side == OrderSide.Buy ? _bids : _asks;

    /// <summary>
    /// Simulates walking the book for a given quantity and returns the average fill price, or null if liquidity is insufficient.
    /// </summary>
    public Price? SimulateAveragePrice(OrderSide side, Quantity quantity)
    {
        SortedDictionary<decimal, Level> levels = side == OrderSide.Buy ? _asks : _bids;
        decimal remaining = quantity.Value;
        decimal cost = 0m;
        byte precision = 0;
        foreach (Level level in levels.Values)
        {
            precision = level.Price.Precision;
            decimal take = Math.Min(remaining, level.Size.Value);
            cost += take * level.Price.Value;
            remaining -= take;
            if (remaining <= 0m)
            {
                break;
            }
        }

        if (remaining > 0m || quantity.IsZero)
        {
            return null;
        }

        return new Price(cost / quantity.Value, precision);
    }

    /// <summary>
    /// Returns the fills obtained by walking the book for a quantity, best price first.
    /// </summary>
    public IReadOnlyList<(Price Price, Quantity Size)> SimulateFills(OrderSide side, Quantity quantity, Price? limitPrice = null)
    {
        if (quantity.Value <= 0m)
        {
            // An order for nothing fills nothing, rather than filling nothing at the best price.
            return [];
        }

        SortedDictionary<decimal, Level> levels = side == OrderSide.Buy ? _asks : _bids;
        List<(Price, Quantity)> fills = new();
        decimal remaining = quantity.Value;
        foreach (Level level in levels.Values)
        {
            if (limitPrice is { } limit)
            {
                bool crosses = side == OrderSide.Buy ? level.Price.Value <= limit.Value : level.Price.Value >= limit.Value;
                if (!crosses)
                {
                    break;
                }
            }

            decimal take = Math.Min(remaining, level.Size.Value);
            fills.Add((level.Price, new Quantity(take, quantity.Precision)));
            remaining -= take;
            if (remaining <= 0m)
            {
                break;
            }
        }

        return fills;
    }

    /// <summary>The one level an L1 book keeps: the highest bid or the lowest ask that carries any size.</summary>
    private static IEnumerable<BookLevel> Best(IReadOnlyList<BookLevel> levels, bool best)
    {
        BookLevel? pick = best
            ? levels.Where(l => !l.Size.IsZero).OrderByDescending(l => l.Price.Value).FirstOrDefault()
            : levels.Where(l => !l.Size.IsZero).OrderBy(l => l.Price.Value).FirstOrDefault();
        return pick is { } level ? [level] : [];
    }

    public override string ToString() => $"OrderBook({MarketKey}, {BookType}, bid={BestBidPrice}, ask={BestAskPrice})";

    private sealed class Level
    {
        public Level(Price price)
        {
            Price = price;
            Size = Quantity.Zero(0);
        }

        public Price Price { get; }

        public Quantity Size { get; private set; }

        public int Count => Orders.Count == 0 ? 1 : Orders.Count;

        public Dictionary<ulong, Quantity> Orders { get; } = new();

        public void Set(Quantity size) => Size = size;

        public void Recompute()
        {
            decimal total = 0m;
            byte precision = 0;
            foreach (Quantity q in Orders.Values)
            {
                total += q.Value;
                precision = Math.Max(precision, q.Precision);
            }

            Size = new Quantity(total, precision);
        }
    }
}
