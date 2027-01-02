using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;

namespace Bytex.Backtest;

/// <summary>
/// Callbacks the matching engine uses to report outcomes to the owning exchange.
/// </summary>
internal interface IMatchingEngineHost
{
    VenueOrderId NextVenueOrderId();

    TradeId NextTradeId();

    decimal NetPosition(MarketKey marketKey);

    decimal HedgePosition(Order order);

    void OnAccepted(Order order, VenueOrderId venueOrderId, UnixNanos ts);

    void OnRejected(Order order, string reason, UnixNanos ts);

    void OnCanceled(Order order, UnixNanos ts);

    void OnExpired(Order order, UnixNanos ts);

    void OnTriggered(Order order, UnixNanos ts);

    void OnUpdated(Order order, Quantity quantity, Price? price, Price? triggerPrice, UnixNanos ts);

    void OnQuoteConverted(Order order, Quantity quantity, UnixNanos ts) =>
        OnUpdated(order, quantity, order.Price, order.TriggerPrice, ts);

    void OnModifyRejected(Order order, string reason, UnixNanos ts);

    void OnCancelRejected(Order order, string reason, UnixNanos ts);

    bool CanFundFill(Order order, Quantity quantity, Price price, LiquiditySide side);

    bool CanFundPlan(Order order, IEnumerable<(Quantity Size, Price Price)> levels, LiquiditySide side);

    void OnFilled(Order order, Quantity lastQty, Price lastPx, LiquiditySide liquiditySide, UnixNanos ts, decimal? fillReferencePrice);
}

/// <summary>
/// Simulates a venue's matching for one instrument against quotes, trades, and bars.
/// </summary>
internal sealed class OrderMatchingEngine
{
    private readonly Instrument _instrument;
    private readonly IMatchingEngineHost _host;
    private readonly FillModel _fillModel;
    private readonly BarExecutionMode _barMode;
    private readonly int _maxBarWalkSteps;
    private readonly TradingSession _session;
    private readonly bool _rejectStopOrdersAtMarket;
    private readonly FillSizing _fillSizing;
    private readonly decimal? _barVolumeShare;
    private readonly List<Order> _orders = new();
    private readonly Dictionary<ClientOrderId, VenueOrderId> _venueIds = new();
    private readonly HashSet<ClientOrderId> _triggered = new();

    // True only while replaying the inside of a bar, where the price is assumed to have traded through everything
    // between the last step and this one. Between bars, and on a quote or a trade, it jumps, so a trigger in between
    // was never traded at.
    private bool _continuousMove;
    private readonly Dictionary<ClientOrderId, decimal> _trailingTriggers = new();
    private readonly Dictionary<ClientOrderId, decimal> _pendingActivation = new();
    // A participation budget can defer a candle-close order until a later market event.
    private readonly Dictionary<ClientOrderId, decimal> _pendingFillReferences = new();
    private decimal? _bid;
    private decimal? _ask;
    private decimal? _last;
    private decimal? _quotedBid;
    private decimal? _quotedAsk;
    private readonly Dictionary<ClientOrderId, decimal> _quoteBudgets = new();

    private decimal? _mark;
    private decimal? _index;
    private bool _quoted;
    private decimal? _print;
    private AggressorSide _aggressor;
    private readonly HashSet<ClientOrderId> _takingLimits = new();
    private readonly Dictionary<ClientOrderId, decimal> _displayLeft = new();
    private UnixNanos _now;
    private UnixNanos? _barInterior;
    private long? _finestBar;

    // What is on offer at the touch, and what orders have already taken of it in this event. Bars carry a volume for a
    // whole bar rather than a size at a price, so a bar-driven run leaves these null: nothing there bounds a fill.
    private decimal? _bidSize;
    private decimal? _askSize;
    private decimal? _printSize;
    private decimal _takenBid;
    private decimal _takenAsk;
    private decimal _takenPrint;

    /// <summary>
    /// What is left of the share of this bar's volume one participant may take. A bar is one length of time and one
    /// budget: the four prices of its path draw on the same one, so an order cannot take the share four times over by
    /// being filled at each of them.
    /// </summary>
    private decimal? _barBudget;

    /// <summary>
    /// The book the venue is matching against, when it has one. A touch is one price and one size; a book is every
    /// price and every size, which is what lets an order larger than the touch pay for the levels it eats rather than
    /// waiting for them.
    /// </summary>
    private OrderBook? _book;
    private bool _bookFromQuote;
    private decimal? _sweptAskBelow;
    private decimal? _sweptBidAbove;

    /// <summary>What orders have already taken from each price of the current book state.</summary>
    private readonly Dictionary<decimal, decimal> _takenAtLevel = new();
    private long _bookRevision;

    /// <summary>
    /// Whether the current synthetic touch came from the candle path.
    /// </summary>
    private bool _fromBar;

    private Bar? _closingBar;
    private readonly bool _liveBook;

    /// <summary>
    /// Where this venue's resting orders stand in the queue at their price. Read while an order is being matched and
    /// advanced afterwards, so a print bounds the fill by the queue as it stood when the print arrived rather than by
    /// the queue the print itself emptied.
    /// </summary>
    private readonly OwnOrderBook _queue = new();

    public OrderMatchingEngine(Instrument instrument, IMatchingEngineHost host, FillModel fillModel, BarExecutionMode barMode, bool rejectStopOrdersAtMarket = true, OmsType oms = OmsType.Netting, FillSizing fillSizing = FillSizing.AvailableSize, decimal? barVolumeShare = null, int maxBarWalkSteps = 10_000, TradingSession session = default, bool liveBook = false)
    {
        _instrument = instrument;
        _host = host;
        _fillModel = fillModel;
        _barMode = barMode;
        _rejectStopOrdersAtMarket = rejectStopOrdersAtMarket;
        _hedging = oms == OmsType.Hedging;
        _fillSizing = fillSizing;
        _barVolumeShare = barVolumeShare;
        _maxBarWalkSteps = Math.Max(4, maxBarWalkSteps);
        _session = session;
        _liveBook = liveBook;
    }

    /// <summary>How many bars were jumped between their four prices because walking them would have cost too much (R8.25).</summary>
    public int BarsNotWalked { get; private set; }

    internal bool WalkedBar { get; private set; }

    internal bool StatedOrderApplied { get; private set; }

    /// <summary>
    /// A hedge can only reduce the leg named by the order, even when the venue net is zero.
    /// </summary>
    private readonly bool _hedging;

    public MarketKey MarketKey => _instrument.Id;

    public decimal? BestBid => _bid;

    public decimal? BestAsk => _ask;

    public decimal? LastPrice => _last;

    // Latest valuation is distinct from the last trade used by last-price triggers.
    internal decimal? LatestPrice { get; private set; }

    public IReadOnlyList<Order> OpenOrders => _orders;

    public int OpenOrderCount => _orders.Count;

    private decimal Tick => _instrument.PriceIncrement.Value;

    // ----- Market data -----

    // Pausing preserves orders and balances, never the liquidity that could execute them.
    internal void ForgetMarket()
    {
        LatestPrice = _bid = _ask = _last = _print = _mark = _index = _quotedBid = _quotedAsk = null;
        _sweptAskBelow = _sweptBidAbove = null;
        _bidSize = _askSize = _printSize = _barBudget = null;
        _quoted = _fromBar = _continuousMove = _bookFromQuote = false;
        _barInterior = null;
        _finestBar = null;
        _book = null;
        _closingBar = null;
        NewTouch();
    }

    internal void ProcessReference(TriggerType type, Price price, UnixNanos ts)
    {
        _now = ts;
        if (type == TriggerType.MarkPrice)
        {
            _mark = price.Value;
        }
        else
        {
            _index = price.Value;
        }

        // A valuation update can trigger an order. It contributes no new
        // executable liquidity and gives resting limits no extra chance to fill.
        Iterate(reference: type);
    }

    public void ProcessQuote(QuoteTick quote, bool preserveBid = false, bool preserveAsk = false)
    {
        _now = quote.CreatedTime;
        _sweptAskBelow = _sweptBidAbove = null;
        LatestPrice = _bid = _quotedBid = quote.Bid.Value;
        _ask = _quotedAsk = quote.Ask.Value;
        _bidSize = quote.BidSize.Value;
        _askSize = quote.AskSize.Value;
        _barBudget = null;
        _fromBar = false;
        _closingBar = null;
        _quoted = true;
        if (_book is not null && !_bookFromQuote &&
            (_book.BestBidPrice != quote.Bid || _book.BestAskPrice != quote.Ask ||
             _book.BestBidSize != quote.BidSize || _book.BestAskSize != quote.AskSize))
        {
            // Depth behind a superseded touch is no longer executable.
            _book = null;
        }

        if (_liveBook && (_book is null || _bookFromQuote))
        {
            _book ??= new OrderBook(quote.MarketKey, BookType.L1);
            _book.Apply(quote);
            _bookFromQuote = true;
            _queue.Observe(_book);
        }

        // An equal-time recovery revision can replace just one side. Preserve
        // executed quantities on the other side for both quote and L1 matching.
        var bidTaken = preserveBid ? _takenBid : 0m;
        var askTaken = preserveAsk ? _takenAsk : 0m;
        var bidLevel = preserveBid ? _takenAtLevel.GetValueOrDefault(quote.Bid.Value) : 0m;
        var askLevel = preserveAsk ? _takenAtLevel.GetValueOrDefault(quote.Ask.Value) : 0m;
        NewTouch();
        _takenBid = bidTaken;
        _takenAsk = askTaken;
        if (bidLevel > 0m) { _takenAtLevel[quote.Bid.Value] = bidLevel; }
        if (askLevel > 0m) { _takenAtLevel[quote.Ask.Value] = askLevel; }
        Iterate();
    }

    public void ProcessTrade(TradeTick trade)
    {
        _now = trade.CreatedTime;
        LatestPrice = _last = trade.Price.Value;
        if (_quotedAsk is { } ask && trade.Price.Value > ask)
        {
            _sweptAskBelow = Math.Max(_sweptAskBelow ?? ask, trade.Price.Value);
        }
        if (_quotedBid is { } bid && trade.Price.Value < bid)
        {
            _sweptBidAbove = Math.Min(_sweptBidAbove ?? bid, trade.Price.Value);
        }
        _printSize = trade.Size.Value;
        _takenPrint = 0m;
        _barBudget = null;
        _fromBar = false;
        _closingBar = null;
        if (!_quoted)
        {
            // Trade-only data: the print is the whole market, so both sides follow it. Dragging each side outwards and
            // never back left the bid at the lowest print of the run and the ask at the highest, which is not a market.
            _bid = _last;
            _ask = _last;
            _bidSize = _askSize = null;
        }
        else
        {
            // Beside real quotes, a print outside the spread drags the side it went through until the next quote.
            if (_last < _bid)
            {
                _bid = _last;
            }

            if (_last > _ask)
            {
                _ask = _last;
            }
        }

        // A trade past a resting order is proof that the queue in front of it had already gone: the market could
        // not have reached that price with it still standing. That was true before this print, so the order is
        // matched against a queue that is already empty.
        _queue.ClearThrough(_instrument.Id, trade.Price.Value);

        _aggressor = trade.Aggressor;
        _print = _last;
        try
        {
            Iterate();
        }
        finally
        {
            _print = null;
        }

        // A trade at the price is the other way round: it is what the orders in front of ours were waiting for, and
        // ours was behind them for the whole of it, so the queue moves after the matching rather than before it.
        // Which queue it served is the side the aggressor took it from; a print naming no aggressor is taken to have
        // hit both.
        if (trade.Aggressor != AggressorSide.Seller)
        {
            _queue.Consume(_instrument.Id, OrderSide.Sell, trade.Price.Value, trade.Size.Value);
        }

        if (trade.Aggressor != AggressorSide.Buyer)
        {
            _queue.Consume(_instrument.Id, OrderSide.Buy, trade.Price.Value, trade.Size.Value);
        }
    }

    public void ProcessBar(Bar bar, Action<UnixNanos>? marginCheck = null)
    {
        // A signal series can overlap prices the execution path has already
        // walked. Select online so chunk boundaries cannot change this decision.
        if (bar.CandleSeries.Spec.IsTimeAggregated)
        {
            long length = bar.CandleSeries.Spec.IntervalNanos;
            if (_finestBar is { } finest && length > finest)
            {
                return;
            }

            _finestBar = length;
        }

        _now = bar.CreatedTime;
        _barBudget = _fillSizing == FillSizing.AvailableSize && _barVolumeShare is { } share
            ? bar.Volume.Value * share
            : null;

        // A timestamped bar covers the interval ending at its stamp. A quote
        // stamped exactly at the expiry instead belongs to the next interval.
        if (bar.CandleSeries.Spec.IsTimeAggregated && _now.Value > 0)
        {
            _barInterior = new UnixNanos(_now.Value - 1);
        }

        bool closeOnly = _barMode == BarExecutionMode.CloseOnly;
        decimal[] path = closeOnly ? [bar.Close.Value] : Path(bar);
        try
        {
            for (int i = 0; i < path.Length; i++)
            {
                bool opening = i == 0 && !closeOnly;
                _continuousMove = i > 0;
                // Consecutive identical anchors are one touch. Preserve both
                // bells when every anchor has the same price.
                while (i + 1 < path.Length && path[i + 1] == path[i])
                {
                    i++;
                }

                _closingBar = i == path.Length - 1 ? bar : null;
                SetPrice(path[i]);
                Iterate(isBarOpen: opening, isBarClose: i == path.Length - 1);
                marginCheck?.Invoke(_now);
            }
        }
        finally
        {
            _barInterior = null;
            _continuousMove = false;
        }

        foreach (Order order in _orders.ToList())
        {
            if (_orders.Contains(order))
            {
                ExpireIfDue(order, _now);
            }
        }
    }

    /// <summary>
    /// The prices of one bar, in the order this venue presents them (R8.25).
    ///
    /// <para>
    /// A bar says what the extremes were and not which came first, so an ordering is always an assumption. The default
    /// assumes the extreme nearer the open came first; <see cref="BarExecutionMode.HighFirst"/> and
    /// <see cref="BarExecutionMode.LowFirst"/> state it outright so that a run can be done both ways and the difference
    /// read as how much of the result depends on the assumption.
    /// </para>
    /// </summary>
    private decimal[] Path(Bar bar)
    {
        decimal open = bar.Open.Value;
        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;
        decimal close = bar.Close.Value;

        StatedOrderApplied = _barMode is BarExecutionMode.HighFirst or BarExecutionMode.LowFirst;
        bool highFirst = _barMode switch
        {
            BarExecutionMode.HighFirst => true,
            BarExecutionMode.LowFirst => false,
            _ => high - open < open - low || (high - open == open - low && close < open),
        };

        decimal[] anchors = highFirst ? [open, high, low, close] : [open, low, high, close];
        return _barMode == BarExecutionMode.TickSizePath ? Walk(anchors) : anchors;
    }

    /// <summary>
    /// The same anchors with every price the instrument trades in between them.
    ///
    /// <para>
    /// A bar whose walk would take more than the configured bound is handed back as its anchors and counted, rather than
    /// walked more coarsely: a step larger than the instrument's own increment is a resolution nobody asked for, and
    /// pretending to a resolution a run did not use is worse than saying how many bars were jumped.
    /// </para>
    /// </summary>
    private decimal[] Walk(decimal[] anchors)
    {
        decimal step = _instrument.PriceIncrement.Value;
        if (step <= 0m)
        {
            return anchors;
        }

        decimal distance = 0m;
        for (int i = 1; i < anchors.Length; i++)
        {
            distance += Math.Abs(anchors[i] - anchors[i - 1]);
        }

        if (distance / step > _maxBarWalkSteps)
        {
            BarsNotWalked++;
            return anchors;
        }

        WalkedBar = true;
        List<decimal> walked = new((int)(distance / step) + anchors.Length) { anchors[0] };
        for (int i = 1; i < anchors.Length; i++)
        {
            decimal from = anchors[i - 1];
            decimal to = anchors[i];
            if (to == from)
            {
                continue;
            }

            decimal direction = to > from ? step : -step;
            for (decimal price = from + direction; to > from ? price < to : price > to; price += direction)
            {
                walked.Add(price);
            }

            walked.Add(to);
        }

        return [.. walked];
    }

    public void ProcessBook(OrderBook book, UnixNanos ts)
    {
        _now = ts;
        _sweptAskBelow = _sweptBidAbove = null;
        _bid = _quotedBid = book.BestBidPrice?.Value;
        _ask = _quotedAsk = book.BestAskPrice?.Value;
        LatestPrice = _bid ?? _ask;
        _bidSize = book.BestBidSize?.Value;
        _askSize = book.BestAskSize?.Value;
        _book = book;
        _bookFromQuote = false;
        _barBudget = null;
        _fromBar = false;
        _closingBar = null;
        _quoted |= _bid is not null || _ask is not null;
        _queue.Observe(book);
        NewTouch();
        Iterate();
    }

    private void SetPrice(decimal price)
    {
        _bid = price;
        _ask = price;
        LatestPrice = _last = price;

        // A bar says what traded over its whole length rather than what was on offer at this price, so what it offers
        // is a share of that: what one participant could plausibly have been. Every price on the bar's path offers
        // what is left of the same budget.
        _bidSize = _barBudget;
        _askSize = _barBudget;
        _printSize = null;
        _fromBar = true;
        // A signal bar has no information about replenishment of the retained book.
        NewTouch(preserveDepth: _liveBook && _book is not null);
    }

    /// <summary>Fresh liquidity: what the last touch offered has been taken or has gone.</summary>
    private void NewTouch(bool preserveDepth = false)
    {
        _takenBid = 0m;
        _takenAsk = 0m;
        _takenPrint = 0m;
        if (preserveDepth) { return; }
        _bookRevision++;
        _takenAtLevel.Clear();
    }

    /// <summary>
    /// What is left at one price of the book: what the level holds, less what orders have already taken from it at
    /// this state of the book.
    /// </summary>
    private decimal LeftAt(decimal price, decimal size) => Math.Max(0m, size - _takenAtLevel.GetValueOrDefault(price));

    /// <summary>
    /// The levels an order that takes would eat, best price first, no further than its limit. A market order has no
    /// limit and eats as deep as the book goes.
    /// </summary>
    private IEnumerable<(decimal Price, decimal Size)> Reachable(Order order, decimal? limit)
    {
        if (_book is null)
        {
            yield break;
        }

        foreach (BookLevel level in order.IsBuy ? _book.Asks() : _book.Bids())
        {
            // Only a print through a level proves it was consumed. A synthetic bar path can coexist with live depth.
            if (order.IsBuy ? level.Price.Value < _sweptAskBelow : level.Price.Value > _sweptBidAbove)
            {
                continue;
            }
            if (limit is { } bound && (order.IsBuy ? level.Price.Value > bound : level.Price.Value < bound))
            {
                yield break;
            }

            decimal left = LeftAt(level.Price.Value, level.Size.Value);
            if (left > 0m)
            {
                yield return (level.Price.Value, left);
            }
        }
    }

    /// <summary>Where the size an order can take at this moment comes from, if anywhere.</summary>
    private enum Liquidity
    {
        /// <summary>Nothing here says what was on offer, so nothing bounds the fill.</summary>
        None,

        /// <summary>The print that reached a resting order.</summary>
        Print,

        /// <summary>The bid: what a seller can hit.</summary>
        Bid,

        /// <summary>The ask: what a buyer can lift.</summary>
        Ask,
    }

    /// <summary>
    /// Which pool of size this fill comes out of. An order that rests is filled by the print that reached it, and
    /// where there is no print - a quote that crossed it - by the side of the market that came to meet it, which is
    /// the same pool an order taking that side would eat.
    /// </summary>
    private Liquidity PoolFor(Order order, LiquiditySide liquiditySide)
    {
        if (_fillSizing == FillSizing.WholeFills)
        {
            return Liquidity.None;
        }

        if (liquiditySide == LiquiditySide.Maker && _print is not null)
        {
            return Liquidity.Print;
        }

        if (order.IsBuy)
        {
            return _askSize is null ? Liquidity.None : Liquidity.Ask;
        }

        return _bidSize is null ? Liquidity.None : Liquidity.Bid;
    }

    /// <summary>
    /// What is left in that pool, or null when nothing bounds the fill. Several orders share one touch: whatever the
    /// first takes is not there for the second.
    /// </summary>
    private decimal? Offered(Liquidity pool) => pool switch
    {
        Liquidity.Bid or Liquidity.Ask when _barBudget is { } budget => budget,
        Liquidity.Print => Math.Max(0m, (_printSize ?? 0m) - _takenPrint),
        Liquidity.Bid when _book?.BestBidPrice is { } bid && !_fromBar => LeftAt(bid.Value, _bidSize ?? 0m),
        Liquidity.Ask when _book?.BestAskPrice is { } ask && !_fromBar => LeftAt(ask.Value, _askSize ?? 0m),
        Liquidity.Bid => Math.Max(0m, (_bidSize ?? 0m) - _takenBid),
        Liquidity.Ask => Math.Max(0m, (_askSize ?? 0m) - _takenAsk),
        _ => null,
    };

    /// <summary>
    /// How many fills this engine bounded, and how much went in under a bound, so a run can say what it assumed
    /// rather than asking to be trusted. What was held back is not counted: an order bounded twice is held back twice
    /// for the same quantity, and adding those up is a number nobody can read.
    /// </summary>
    public int BoundedFills { get; private set; }

    /// <inheritdoc cref="BoundedFills"/>
    public decimal BoundedQuantity { get; private set; }

    /// <summary>Whether any fill here came out of walking a book, rather than out of a touch or a bar's share.</summary>
    public bool WalkedTheBook { get; private set; }

    /// <summary>Records what an order took, so the next one at the same touch finds that much less.</summary>
    private void Take(Liquidity pool, decimal quantity)
    {
        if (_barBudget is { } budget && pool is Liquidity.Bid or Liquidity.Ask)
        {
            _barBudget = Math.Max(0m, budget - quantity);
        }

        if (!_fromBar && _book is not null && pool is Liquidity.Bid or Liquidity.Ask &&
            (pool == Liquidity.Bid ? _book.BestBidPrice : _book.BestAskPrice) is { } level)
        {
            _takenAtLevel[level.Value] = _takenAtLevel.GetValueOrDefault(level.Value) + quantity;
        }

        switch (pool)
        {
            case Liquidity.Print:
                _takenPrint += quantity;
                break;
            case Liquidity.Bid:
                _takenBid += quantity;
                break;
            case Liquidity.Ask:
                _takenAsk += quantity;
                break;
            default:
                break;
        }
    }

    // ----- Commands -----

    /// <summary>
    /// Works an order. <c>announcedAs</c> is the venue order id an order was already announced under, for one that was
    /// accepted while it waited for something else - an OTO child holding for its parent. Such an order keeps that id
    /// and is not announced as accepted a second time.
    /// </summary>
    public void ProcessOrder(Order order, UnixNanos ts, VenueOrderId? announcedAs = null)
    {
        try
        {
            SubmitOrder(order, ts, announcedAs);
        }
        finally
        {
            ReconcileQueue();
        }
    }

    private void SubmitOrder(Order order, UnixNanos ts, VenueOrderId? announcedAs)
    {
        _now = ts;
        if (_venueIds.ContainsKey(order.ClientOrderId))
        {
            _host.OnRejected(order, "duplicate client order id", ts);
            return;
        }

        if (ExpireIfDue(order, ts))
        {
            return;
        }

        if (order.IsReduceOnly && !WouldReduce(order))
        {
            _host.OnRejected(order, "reduce-only order would increase position", ts);
            return;
        }

        if (order is TrailingStopMarketOrder { TrailingOffsetType: not (TrailingOffsetType.Price or TrailingOffsetType.Ticks or TrailingOffsetType.BasisPoints) }
            or TrailingStopLimitOrder { TrailingOffsetType: not (TrailingOffsetType.Price or TrailingOffsetType.Ticks or TrailingOffsetType.BasisPoints) })
        {
            _host.OnRejected(order, "unsupported simulated trailing offset unit", ts);
            return;
        }

        if (announcedAs is null && !Auction(order) && order.IsPostOnly && order.Type == OrderType.Limit && order.Price is { } postPrice && Crosses(order.Side, postPrice.Value))
        {
            _host.OnRejected(order, "post-only order would have crossed the book", ts);
            return;
        }

        // A held bracket leg has already passed admission. Crossing its trigger during the entry
        // move should execute the stop, using the gap/continuous pricing rules below.
        if (announcedAs is null && order.TriggerPrice is { } trigger && RejectThroughMarket(order, trigger))
        {
            // The trigger is a Price and formats itself; the two sides of the market are bare decimals.
            _host.OnRejected(
                order,
                string.Create(CultureInfo.InvariantCulture, $"stop trigger {trigger} is already through the market (bid={_bid}, ask={_ask})"),
                ts);
            return;
        }

        VenueOrderId venueOrderId = announcedAs ?? _host.NextVenueOrderId();
        _venueIds[order.ClientOrderId] = venueOrderId;
        void Accept()
        {
            if (announcedAs is null)
            {
                _host.OnAccepted(order, venueOrderId, ts);
            }
        }

        if (Auction(order))
        {
            _orders.Add(order);
            Accept();
            return;
        }

        if (order.Type == OrderType.Market || order.Type == OrderType.MarketToLimit)
        {
            Accept();
            FillMarket(order, LiquiditySide.Taker);
            return;
        }

        // The order is in the book before its owner is told it was accepted: anything the owner does on that news - a
        // cancel it owed the order, for one - reaches a venue that already holds it.
        _orders.Add(order);
        Accept();
        if (order.IsClosed || !_orders.Contains(order))
        {
            return;
        }

        if (order.Type is OrderType.TrailingStopMarket or OrderType.TrailingStopLimit)
        {
            InitializeTrailing(order);
        }

        if (AwaitingActivation(order))
        {
            return;
        }

        // A callback may submit during a bar step. Its order did not rest
        // through that move, so a touched trigger must use the current price.
        bool continuous = _continuousMove;
        _continuousMove = continuous && announcedAs is not null;
        try { MatchOrder(order, aggressive: announcedAs is null || !order.IsPostOnly); }
        finally { _continuousMove = continuous; }
    }

    /// <summary>
    /// Puts back an order that was resting here before a restart. Nothing is checked and no event is raised: the order was
    /// accepted once already, and its owner knows it as accepted. A trailing order keeps trailing from the trigger it had
    /// reached, so it is never reset to a trigger measured from today's price.
    /// </summary>
    internal SimulatedMatchingSnapshot CaptureMatching(Order order) => new(
        _displayLeft.TryGetValue(order.ClientOrderId, out var visible) ? visible : null,
        _takingLimits.Contains(order.ClientOrderId), order.Type == OrderType.Market && !Auction(order) && _barVolumeShare is not null,
        _quoteBudgets.TryGetValue(order.ClientOrderId, out var budget) ? budget : null,
        _pendingActivation.ContainsKey(order.ClientOrderId));

    public void RestoreOrder(Order order, VenueOrderId venueOrderId) => RestoreOrder(order, venueOrderId, null);

    internal void RestoreOrder(Order order, VenueOrderId venueOrderId, SimulatedMatchingSnapshot? state)
    {
        try
        {
            ValidateRecovery(order, state);
            PutBack(order, venueOrderId, state);
        }
        finally
        {
            ReconcileQueue();
        }
    }

    internal void ValidateRecovery(Order order, SimulatedMatchingSnapshot? state)
    {
        ArgumentNullException.ThrowIfNull(order);
        bool trailing = order.Type is OrderType.TrailingStopMarket or OrderType.TrailingStopLimit;
        bool participating = order.Type == OrderType.Market && _barVolumeShare is not null &&
            (state?.Participating == true || (state is null && !order.FilledQuantity.IsZero));
        if ((order.Type == OrderType.Market || (order.Type == OrderType.MarketToLimit && order.Price is null)) && !Auction(order) && !participating)
        {
            throw new ArgumentException($"A {order.Type} order with time in force {order.TimeInForce} does not rest at a venue, so there is nothing to restore.", nameof(order));
        }

        if (state?.PendingActivation == true && (!trailing || ActivationPriceOf(order) is null ||
            !order.FilledQuantity.IsZero || order.Events.Any(e => e is OrderTriggered)))
        {
            throw new InvalidDataException("A dormant trailing order requires an untriggered activation price.");
        }
        if (trailing && order.TriggerPrice is null && state?.PendingActivation != true)
        {
            throw new ArgumentException($"A {order.Type} order can only be restored with the trigger price it had reached; without it the trail would start again from today's price.", nameof(order));
        }

        if (state?.DisplayLeft is { } visible && (order.DisplayQuantity is not { } display || visible <= 0m || visible > display.Value) ||
            state?.QuoteBudget is { } budget && (!order.IsQuoteQuantity || budget < Spent(order)))
        { throw new InvalidDataException("Recovered matching state is inconsistent with its order."); }
    }

    private void PutBack(Order order, VenueOrderId venueOrderId, SimulatedMatchingSnapshot? state)
    {
        if (_venueIds.ContainsKey(order.ClientOrderId))
        {
            throw new InvalidOperationException($"Order {order.ClientOrderId} is already at the venue.");
        }

        _venueIds[order.ClientOrderId] = venueOrderId;
        _orders.Add(order);
        if (order.Status == OrderStatus.Triggered || order.Events.Any(e => e is OrderTriggered) ||
            (!order.FilledQuantity.IsZero && order.TriggerPrice is not null))
        {
            _triggered.Add(order.ClientOrderId);
        }

        if (state?.DisplayLeft is { } visible) { _displayLeft[order.ClientOrderId] = visible; }
        if (state?.Taking == true) { _takingLimits.Add(order.ClientOrderId); }
        if (state?.QuoteBudget is { } quoteBudget) { _quoteBudgets[order.ClientOrderId] = quoteBudget; }
        if (order.Type is OrderType.TrailingStopMarket or OrderType.TrailingStopLimit)
        {
            if (state?.PendingActivation == true)
            {
                _pendingActivation[order.ClientOrderId] = ActivationPriceOf(order)!.Value;
            }
            else { _trailingTriggers[order.ClientOrderId] = order.TriggerPrice!.Value.Value; }
        }
    }

    public void ProcessModify(Order order, Quantity? quantity, Price? price, Price? triggerPrice, UnixNanos ts)
    {
        try
        {
            ModifyOrder(order, quantity, price, triggerPrice, ts);
        }
        finally
        {
            ReconcileQueue();
        }
    }

    private bool RejectThroughMarket(Order order, Price trigger) =>
        _rejectStopOrdersAtMarket &&
        order.Type is OrderType.StopMarket or OrderType.StopLimit or OrderType.TrailingStopMarket or OrderType.TrailingStopLimit &&
        (ActivationPriceOf(order) is not { } activation || IsTouched(order.Side, activation, order.TriggerType)) &&
        IsStopTriggered(order.Side, trigger.Value, order.TriggerType);

    private void ModifyOrder(Order order, Quantity? quantity, Price? price, Price? triggerPrice, UnixNanos ts)
    {
        _now = ts;
        if (!_orders.Contains(order))
        {
            _host.OnModifyRejected(order, "order not open at venue", ts);
            return;
        }

        if (ExpireIfDue(order, ts))
        {
            return;
        }

        if (triggerPrice is { } trigger && !_triggered.Contains(order.ClientOrderId) && RejectThroughMarket(order, trigger))
        {
            _host.OnModifyRejected(order, "amended stop trigger is already through the market", ts);
            return;
        }

        if (order.IsPostOnly && RestingPrice(order) is { } resting && Crosses(order.Side, price?.Value ?? resting))
        {
            _host.OnModifyRejected(order, "post-only modification would have crossed the book", ts);
            return;
        }

        Quantity newQuantity = quantity ?? order.Quantity;
        if (order.IsQuoteQuantity && quantity is { } amendedBudget)
        {
            decimal remaining = amendedBudget.Value - Spent(order);
            if (remaining <= 0m)
            {
                _host.OnModifyRejected(order, "amended quote budget does not exceed the executed value", ts);
                return;
            }
            if (order.QuantityInBase && (price ?? order.Price)?.Value is { } basis)
            {
                newQuantity = _instrument.MakeQuantity(order.FilledQuantity.Value + ContractsForQuote(remaining, basis).Value);
            }
        }
        if (newQuantity <= order.FilledQuantity)
        {
            _host.OnModifyRejected(order, "new quantity does not exceed filled quantity", ts);
            return;
        }

        if (newQuantity > order.Quantity || (price is { } amended && amended.Value != order.Price?.Value))
        {
            RejoinQueue(order, price?.Value);
        }

        if (order.IsQuoteQuantity && quantity is { } newBudget) { _quoteBudgets[order.ClientOrderId] = newBudget.Value; }
        _host.OnUpdated(order, newQuantity, price ?? order.Price, triggerPrice ?? order.TriggerPrice, ts);
        if (order.IsClosed || !_orders.Contains(order) || _pendingActivation.ContainsKey(order.ClientOrderId))
        {
            return;
        }

        if (triggerPrice is not null && _trailingTriggers.ContainsKey(order.ClientOrderId))
        {
            _trailingTriggers[order.ClientOrderId] = triggerPrice.Value.Value;
        }

        MatchOrder(order, aggressive: true);
    }

    public void ProcessCancel(Order order, UnixNanos ts)
    {
        _now = ts;
        if (!_orders.Remove(order))
        {
            _host.OnCancelRejected(order, "order not open at venue", ts);
            return;
        }

        Cleanup(order);
        ReconcileQueue();
        _host.OnCanceled(order, ts);
    }

    public void ProcessCancelAll(OrderSide? side, StrategyId? strategyId, UnixNanos ts)
    {
        _now = ts;
        foreach (Order order in _orders.Where(o => (side is null || o.Side == side) && (strategyId is null || o.StrategyId == strategyId)).ToList())
        {
            if (!_orders.Remove(order))
            {
                continue;
            }

            Cleanup(order);
            ReconcileQueue();
            _host.OnCanceled(order, ts);
        }
    }

    public VenueOrderId? VenueOrderIdFor(ClientOrderId id) => _venueIds.TryGetValue(id, out VenueOrderId v) ? v : null;

    // ----- Matching -----

    private void Iterate(bool isBarOpen = false, bool isBarClose = false, TriggerType? reference = null)
    {
        try
        {
            IterateOrders(isBarOpen, isBarClose, reference);
        }
        finally
        {
            ReconcileQueue();
        }
    }

    private void RejoinQueue(Order order, decimal? amendedPrice = null)
    {
        if (_queue.PriceOf(order.ClientOrderId) is not null && _orders.Remove(order))
        {
            _orders.Add(order);
            _queue.Left(order.ClientOrderId);
            _displayLeft.Remove(order.ClientOrderId);
            if (amendedPrice is { } price) { _queue.Joined(order, price, _book, _now); }
            else { ReconcileQueue(); }
        }
    }

    /// <summary>
    /// Brings the queue into step with what is actually resting here: an order that has come to rest at a price joins
    /// the back of the queue at that price, one that was repriced joins the back of the new one, and one that has
    /// stopped resting is forgotten. Doing it in one place rather than on each of the many ways an order arrives or
    /// leaves is what keeps an order from being reported as standing in a queue it is not in.
    /// </summary>
    private void ReconcileQueue()
    {
        if (_orders.Count == 0 && _queue.Count == 0)
        {
            return;
        }

        List<ClientOrderId> resting = new();
        foreach (Order order in _orders)
        {
            if (RestingPrice(order) is not { } price)
            {
                continue;
            }

            resting.Add(order.ClientOrderId);
            if (_queue.PriceOf(order.ClientOrderId) != price)
            {
                _queue.Joined(order, price, _book, _now);
            }
        }

        _queue.RetainOnly(resting);
    }

    /// <summary>
    /// The price an order is standing in a queue at, or null for one that is not standing in any: a stop still
    /// waiting for its trigger is a promise to the venue rather than size in the book, and a market order never rests
    /// at a price at all.
    /// </summary>
    private decimal? RestingPrice(Order order)
    {
        if (Auction(order) || order.Price is not { } price || _pendingActivation.ContainsKey(order.ClientOrderId))
        {
            return null;
        }

        return order.Type switch
        {
            OrderType.Limit or OrderType.MarketToLimit => price.Value,
            OrderType.StopLimit or OrderType.TrailingStopLimit or OrderType.LimitIfTouched => _triggered.Contains(order.ClientOrderId) ? price.Value : null,
            _ => null,
        };
    }

    /// <summary>How much size is still ahead of that order at its price, for whoever asks the venue.</summary>
    public decimal? SizeAhead(ClientOrderId clientOrderId) => _queue.SizeAhead(clientOrderId);

    /// <inheritdoc cref="OwnOrderBook.QueuePosition"/>
    public int? QueuePosition(ClientOrderId clientOrderId) => _queue.QueuePosition(clientOrderId);

    private Order[] PriceTimeOrder()
    {
        Order[] snapshot = _orders.ToArray();
        if (snapshot.Length < 2) { return snapshot; }

        // Retain the slots of auctions and dormant conditionals. Only resting
        // orders competing for the same side of liquidity get ranked together.
        Rank(OrderSide.Buy);
        Rank(OrderSide.Sell);
        return snapshot;

        void Rank(OrderSide side)
        {
            var slots = new List<int>();
            for (int i = 0; i < snapshot.Length; ++i)
            {
                if (snapshot[i].Side == side && RestingPrice(snapshot[i]) != null) { slots.Add(i); }
            }
            if (slots.Count < 2) { return; }
            var ranked = slots.Select(i => snapshot[i])
                .OrderBy(o => side == OrderSide.Buy ? -o.Price!.Value.Value : o.Price!.Value.Value)
                .ThenBy(o => _queue.PriorityOf(o.ClientOrderId))
                .ToArray();
            for (int i = 0; i < slots.Count; ++i) { snapshot[slots[i]] = ranked[i]; }
        }
    }

    private void IterateOrders(bool isBarOpen, bool isBarClose, TriggerType? reference)
    {
        if (_orders.Count == 0)
        {
            return;
        }

        foreach (Order order in PriceTimeOrder())
        {
            if (!_orders.Contains(order))
            {
                continue;
            }

            if (reference is { } type && (order.TriggerType != type || _triggered.Contains(order.ClientOrderId)))
            {
                continue;
            }

            if (ExpireIfDue(order, _now, _barInterior))
            {
                continue;
            }

            if (Auction(order))
            {
                if (order.TimeInForce == TimeInForce.AtTheOpen ? isBarOpen : isBarClose)
                {
                    FillAtTheBell(order);
                }

                continue;
            }

            if (AwaitingActivation(order))
            {
                continue;
            }

            UpdateTrailing(order);
            MatchOrder(order, aggressive: false);
        }
    }

    private static bool Auction(Order order) => order.TimeInForce is TimeInForce.AtTheOpen or TimeInForce.AtTheClose;

    internal UnixNanos? Deadline(Order order) => order.TimeInForce switch
    {
        TimeInForce.Gtd => order.ExpireTime,
        // The DAY session starts at venue acceptance, even if the insert crossed a session boundary.
        TimeInForce.Day when order.TsAccepted is { } accepted => _session.NextEnd(accepted),
        _ => null,
    };

    internal void ExpireResting(UnixNanos time)
    {
        var due = _orders.Where(order => Deadline(order) is { } deadline && deadline <= time).ToArray();
        if (due.Length == 0) { return; }
        foreach (Order order in due)
        {
            if (_orders.Contains(order)) { ExpireIfDue(order, time); }
        }
        ReconcileQueue();
    }

    private bool ExpireIfDue(Order order, UnixNanos now, UnixNanos? interior = null)
    {
        UnixNanos at = interior ?? now;
        if (Deadline(order) is { } expiry && at >= expiry)
        {
            Close(order);
            _host.OnExpired(order, interior.HasValue || order.TsAccepted is null ? now : expiry);
            return true;
        }

        return false;
    }

    private void MatchOrder(Order order, bool aggressive)
    {
        if (order.IsClosed || Auction(order))
        {
            return;
        }

        if (order.Type is OrderType.TrailingStopMarket or OrderType.TrailingStopLimit &&
            !_trailingTriggers.ContainsKey(order.ClientOrderId))
        {
            InitializeTrailing(order);
            if (order.IsClosed || !_trailingTriggers.ContainsKey(order.ClientOrderId))
            {
                return;
            }
        }

        bool triggered = _triggered.Contains(order.ClientOrderId);

        switch (order.Type)
        {
            case OrderType.Limit:
                MatchLimit(order, order.Price!.Value.Value, aggressive);
                break;

            case OrderType.StopMarket:
            case OrderType.TrailingStopMarket:
                if (!triggered && IsStopTriggered(order.Side, CurrentTrigger(order), order.TriggerType))
                {
                    if (Trigger(order))
                    {
                        FillStopMarket(order);
                    }
                }
                else if (triggered)
                {
                    FillMarket(order, LiquiditySide.Taker);
                }

                break;

            case OrderType.StopLimit:
            case OrderType.TrailingStopLimit:
                if (!triggered && IsStopTriggered(order.Side, CurrentTrigger(order), order.TriggerType))
                {
                    if (Trigger(order))
                    {
                        MatchTriggeredLimit(order);
                    }
                }
                else if (triggered)
                {
                    MatchLimit(order, order.Price!.Value.Value, aggressive);
                }

                break;

            case OrderType.Market:
                // Here only as what is left of an order working at a participation rate: it keeps taking the market.
                FillMarket(order, LiquiditySide.Taker);
                break;

            case OrderType.MarketToLimit:
                // A remainder that could not be filled whole has taken the market's price and is a limit order at it
                // from then on. One waiting for the opening or the closing has no price yet and waits for its bell.
                if (order.Price is { } resting)
                {
                    MatchLimit(order, resting.Value, aggressive);
                }

                break;

            case OrderType.MarketIfTouched:
                if (!triggered && IsTouched(order.Side, order.TriggerPrice!.Value.Value, order.TriggerType))
                {
                    if (Trigger(order))
                    {
                        FillMarket(order, LiquiditySide.Taker, order.TriggerPrice!.Value.Value);
                    }
                }
                else if (triggered)
                {
                    FillMarket(order, LiquiditySide.Taker);
                }

                break;

            case OrderType.LimitIfTouched:
                if (!triggered && IsTouched(order.Side, order.TriggerPrice!.Value.Value, order.TriggerType))
                {
                    if (Trigger(order))
                    {
                        MatchTriggeredLimit(order);
                    }
                }
                else if (triggered)
                {
                    MatchLimit(order, order.Price!.Value.Value, aggressive);
                }

                break;
        }
    }

    private void MatchTriggeredLimit(Order order)
    {
        decimal price = order.Price!.Value.Value;
        if (!_continuousMove)
        {
            MatchLimit(order, price, aggressive: true);
            return;
        }

        decimal trigger = CurrentTrigger(order);
        if (order.IsBuy ? price >= trigger : price <= trigger)
        {
            if (order.IsPostOnly)
            {
                Close(order);
                Cancel(order);
                return;
            }

            _takingLimits.Add(order.ClientOrderId);
            Take(order, trigger, price);
        }
        else if (order.TimeInForce is TimeInForce.Ioc or TimeInForce.Fok)
        {
            Close(order);
            Cancel(order);
        }
        else
        {
            MatchLimit(order, price, aggressive: false);
        }
    }

    private void MatchLimit(Order order, decimal limitPrice, bool aggressive)
    {
        if (!aggressive && _print is { } printed)
        {
            bool throughPrice = order.IsBuy ? printed < limitPrice : printed > limitPrice;
            bool servesSide = order.IsBuy ? _aggressor != AggressorSide.Buyer : _aggressor != AggressorSide.Seller;
            if (throughPrice || (servesSide && printed == limitPrice && _fillModel.IsLimitFilled()))
            {
                Fill(order, limitPrice, LiquiditySide.Maker);
            }

            return;
        }

        decimal? opposite = order.IsBuy ? _ask : _bid;
        if (opposite is null)
        {
            if (aggressive && order.TimeInForce is TimeInForce.Ioc or TimeInForce.Fok)
            {
                Close(order);
                Cancel(order);
            }

            return;
        }

        bool through = order.IsBuy ? opposite.Value < limitPrice : opposite.Value > limitPrice;
        bool touch = opposite.Value == limitPrice;

        // A crossing remainder keeps taking the available price until the
        // market moves away. Once it rests it participates at its limit.
        if (!through && !touch)
        {
            _takingLimits.Remove(order.ClientOrderId);
        }

        if ((aggressive || _takingLimits.Contains(order.ClientOrderId)) && (through || touch))
        {
            if (order.IsPostOnly)
            {
                Close(order);
                Cancel(order);
                return;
            }

            _takingLimits.Add(order.ClientOrderId);
            // Crossing on arrival takes as far into the book as its own price allows.
            Take(order, opposite.Value, limitPrice);
            return;
        }

        if (!aggressive && (through || (touch && _fillModel.IsLimitFilled())))
        {
            if (_book is not null && !_bookFromQuote && _fillSizing != FillSizing.WholeFills && (_liveBook || !_fromBar))
            {
                Take(order, opposite.Value, limitPrice, maker: true);
            }
            else { Fill(order, limitPrice, LiquiditySide.Maker); }
            return;
        }

        if (aggressive && order.TimeInForce is TimeInForce.Ioc or TimeInForce.Fok)
        {
            _orders.Remove(order);
            Cleanup(order);
            _host.OnCanceled(order, _now);
        }
    }

    /// <summary>
    /// An order that takes part in the opening or the closing. A limit order keeps its limit there: it fills only if the
    /// price of the auction is at or inside it, and otherwise expires, because there is no later auction for it to wait
    /// for. Anything without a price fills at the auction price.
    /// </summary>
    private void FillAtTheBell(Order order)
    {
        if (order.Type is OrderType.TrailingStopMarket or OrderType.TrailingStopLimit)
        {
            InitializeTrailing(order);
        }
        bool eligible = order.Type switch
        {
            OrderType.StopLimit or OrderType.StopMarket or OrderType.TrailingStopMarket or OrderType.TrailingStopLimit =>
                !_pendingActivation.ContainsKey(order.ClientOrderId) && IsStopTriggered(order.Side, CurrentTrigger(order), order.TriggerType),
            OrderType.LimitIfTouched or OrderType.MarketIfTouched => IsTouched(order.Side, CurrentTrigger(order), order.TriggerType),
            _ => true,
        };
        if (!eligible)
        {
            Close(order);
            _host.OnExpired(order, _now);
            return;
        }
        if (order.TriggerPrice.HasValue && !Trigger(order)) { return; }
        decimal? opposite = order.IsBuy ? _ask : _bid;
        if (order.Price is { } limit)
        {
            if (opposite is { } reference && (order.IsBuy ? reference <= limit.Value : reference >= limit.Value))
            {
                Fill(order, reference, LiquiditySide.Taker);
            }
        }
        else
        {
            FillMarket(order, LiquiditySide.Taker);
        }

        if (!order.IsClosed && _orders.Contains(order))
        {
            Close(order);
            _host.OnExpired(order, _now);
        }
    }

    private void FillMarket(Order order, LiquiditySide side, decimal? triggeredAt = null)
    {
        decimal? opposite = order.IsBuy ? _ask : _bid;
        if (opposite is null)
        {
            if (_triggered.Contains(order.ClientOrderId)) { return; }
            Close(order);
            if (order.FilledQuantity.IsZero) { _host.OnRejected(order, "no market price available", _now); }
            else { Cancel(order); }
            return;
        }

        // The price traded through the trigger to get here, so that is where the order became a market order. Filling
        // at the extreme the path reached would be a price no real fill could have had.
        decimal price = _continuousMove && triggeredAt is { } touched ? touched : opposite.Value;
        if (order.Type == OrderType.MarketToLimit && _book is not null && (_liveBook || !_fromBar) &&
            _fillSizing != FillSizing.WholeFills)
        {
            var top = Reachable(order, null).FirstOrDefault(level => !_instrument.MakeQuantity(level.Size).IsZero);
            if (top.Size == 0m)
            {
                Close(order);
                Cancel(order);
                return;
            }

            price = top.Price;
        }
        decimal adjustment = _fillModel.IsSlipped() ? (order.IsBuy ? Tick : -Tick) : 0m;
        price += adjustment;

        if (order.Type == OrderType.MarketToLimit)
        {
            _host.OnUpdated(order, order.Quantity, _instrument.MakePrice(price), null, _now);
        }

        if (side == LiquiditySide.Taker)
        {
            // A market-to-limit order takes no further than the price it came to rest at; a market order has no such
            // bound and eats as deep as the book goes.
            Take(order, price, order.Type == OrderType.MarketToLimit ? price : null, adjustment);
            return;
        }

        Fill(order, price, side);
    }

    private void FillStopMarket(Order order)
    {
        decimal? opposite = order.IsBuy ? _ask : _bid;
        if (opposite is null)
        {
            return;
        }

        decimal price = _continuousMove ? CurrentTrigger(order) : opposite.Value;
        decimal adjustment = _fillModel.IsStopFilled() ? 0m : (order.IsBuy ? Tick : -Tick);
        Take(order, price + adjustment, null, adjustment);
    }

    /// <summary>
    /// An order that takes. With a book, it eats the levels it can reach, best price first, paying what each one
    /// costs - a size larger than the touch pays for the depth it takes rather than waiting for it, which is the
    /// difference between the touch and a book. Without a book it fills at the touch as it did before.
    /// </summary>
    private void Take(Order order, decimal touchPrice, decimal? limit, decimal adjustment = 0m, bool maker = false)
    {
        bool useBook = _book is not null && _fillSizing != FillSizing.WholeFills && (_liveBook || !_fromBar);
        if (!useBook)
        {
            if (_closingBar is { } bar && order.Type == OrderType.Market && limit is null && touchPrice == bar.Close.Value)
            {
                decimal close = bar.Close.Value;
                decimal offset = order.IsBuy ? Math.Max(0m, bar.High.Value - close) : Math.Min(0m, bar.Low.Value - close);
                touchPrice = _instrument.MakePrice(close + offset / 2m).Value;
                _pendingFillReferences[order.ClientOrderId] = close;
            }

            Fill(order, touchPrice, LiquiditySide.Taker);
            return;
        }

        // Plan in executable lots. A fill callback may submit another order before the walk returns.
        // Reserve every selected level before dispatch and release only the unexecuted portion on exit.
        decimal? budget = order.IsQuoteQuantity ? RemainingBudget(order) : null;
        decimal target = order.LeavesQuantity.Value;
        decimal planned = 0m;
        bool reduce = order.IsReduceOnly;
        decimal capacity = reduce ? (WouldReduce(order) ? Math.Abs(TargetPosition(order)) : 0m) : decimal.MaxValue;
        if (reduce && capacity == 0m)
        {
            Close(order);
            Cancel(order);
            return;
        }
        if (maker && order.DisplayQuantity is { } display)
        {
            target = Math.Min(target, _displayLeft.GetValueOrDefault(order.ClientOrderId, display.Value));
        }
        List<(decimal Price, decimal Size)> plan = new();
        foreach ((decimal price, decimal size) in Reachable(order, limit))
        {
            decimal available = _instrument.MakeQuantity(size).Value;
            if (available == 0m)
            {
                continue;
            }

            decimal executionPrice = maker ? limit!.Value : price + adjustment;
            if (budget is { } funds)
            {
                target = planned + ContractsForQuote(funds, executionPrice).Value;
            }

            decimal take = _instrument.MakeQuantity(Math.Min(available, Math.Min(target, capacity) - planned)).Value;
            if (take == 0m)
            {
                break;
            }

            plan.Add((price, take));
            planned += take;
            if (order.Type == OrderType.MarketToLimit || planned == target || planned == capacity)
            {
                break;
            }

            if (budget is not null)
            {
                budget -= take * QuoteCost(executionPrice);
            }
        }

        if (order.TimeInForce == TimeInForce.Fok && (planned < target ||
            !_host.CanFundPlan(order, plan.Select(level => (_instrument.MakeQuantity(level.Size),
                _instrument.MakePrice(maker ? limit!.Value : level.Price + adjustment))),
                maker ? LiquiditySide.Maker : LiquiditySide.Taker)))
        {
            Close(order);
            Cancel(order);
            return;
        }

        int completed = 0;
        foreach ((decimal price, decimal size) in plan)
        {
            _takenAtLevel[price] = _takenAtLevel.GetValueOrDefault(price) + size;
        }

        long revision = _bookRevision;
        try
        {
            if (budget is not null && (plan.Count != 0 || target == 0m)
                && !ApplyConversion(order, target, touchPrice))
            {
                Close(order);
                return;
            }

            foreach ((decimal price, decimal size) in plan)
            {
                if (order.IsClosed || revision != _bookRevision ||
                    (limit.HasValue && order.Price is { } current && (order.IsBuy ? price > current.Value : price < current.Value)))
                {
                    break;
                }

                decimal before = order.FilledQuantity.Value;
                Fill(order, maker ? limit!.Value : price + adjustment, maker ? LiquiditySide.Maker : LiquiditySide.Taker, size, walking: true);
                decimal filled = order.FilledQuantity.Value - before;
                if (filled < size && revision == _bookRevision)
                {
                    _takenAtLevel[price] -= size - filled;
                }

                completed++;
                if (filled <= 0m)
                {
                    break;
                }

                WalkedTheBook |= !_bookFromQuote;
            }
        }
        finally
        {
            for (int i = completed; revision == _bookRevision && i < plan.Count; i++)
            {
                _takenAtLevel[plan[i].Price] -= plan[i].Size;
            }
        }

        if (order.IsClosed || order.LeavesQuantity.Value <= 0m)
        {
            return;
        }

        // The walk is over and the order is not done: it has eaten everything it could reach. What becomes of the
        // rest is the same rule as anywhere else - a market order and an immediate-or-cancel order give it up, a
        // market-to-limit order rests it at the price it got, a limit order goes on resting at its own.
        if (ExecutesAtMarket(order) || order.TimeInForce is TimeInForce.Ioc or TimeInForce.Fok)
        {
            Close(order);
            Cancel(order);
            return;
        }

        if (order.Type == OrderType.MarketToLimit && !_orders.Contains(order))
        {
            _orders.Add(order);
        }
    }

    /// <summary>
    /// One fill of one order at one price. <c>offeredOverride</c> is what this fill may take when the caller has
    /// already worked it out - one level of a book it is walking; null leaves the fill to find its own bound from the
    /// touch.
    /// </summary>
    private void Fill(Order order, decimal price, LiquiditySide liquiditySide, decimal? offeredOverride = null, bool walking = false)
    {
        if (!walking && order.IsQuoteQuantity && !ApplyConversion(order, ContractsForQuote(RemainingBudget(order), price).Value, price))
        {
            Close(order);
            return;
        }

        decimal wanted = order.LeavesQuantity.Value;
        if (wanted <= 0m)
        {
            Close(order);
            return;
        }

        // Reduce-only is checked when the order arrives and never again, so an order resting while something else
        // reduced the position would close what was left and open the other side with the rest. It closes at most what
        // is there, and whatever it cannot close is cancelled, as a venue does.
        bool cancelRemainder = false;
        if (order.IsReduceOnly)
        {
            decimal room = Math.Abs(TargetPosition(order));
            if (!WouldReduce(order) || room <= 0m)
            {
                Close(order);
                Cancel(order);
                return;
            }

            if (room < wanted)
            {
                wanted = room;
                cancelRemainder = true;
            }
        }

        // An iceberg shows only part of itself, and only what is shown can be taken before the rest becomes visible.
        Liquidity pool = offeredOverride is null ? PoolFor(order, liquiditySide) : Liquidity.None;
        decimal? offered = offeredOverride ?? Offered(pool);

        // A print at our price belongs to whoever was resting there before us. Only what is left of it once the queue
        // in front has been served reaches our order - which is the difference between a limit order at the front of
        // the book and the same limit order at the back of it.
        if (pool == Liquidity.Print && _queue.SizeAhead(order.ClientOrderId) is { } ahead && ahead > 0m)
        {
            offered = Math.Max(0m, (offered ?? 0m) - ahead);
        }

        if (_fillSizing != FillSizing.WholeFills && liquiditySide == LiquiditySide.Maker && order.DisplayQuantity is { } shown && shown.Value > 0m)
        {
            decimal visible = _displayLeft.GetValueOrDefault(order.ClientOrderId, shown.Value);
            offered = offered is { } available ? Math.Min(available, visible) : visible;
        }

        // Whether the bound is a rate of participation over a bar rather than a book: it decides what happens to what
        // the order could not take, because a bar that had no more to give is not a book that has run out.
        bool participating = _barBudget is not null && pool is Liquidity.Bid or Liquidity.Ask;
        Quantity fill = _instrument.MakeQuantity(offered is { } limit ? Math.Min(wanted, limit) : wanted);
        // Fill or kill is decided before a walk begins, over everything the order can reach; one level of it is not
        // the question.
        if (!walking && order.TimeInForce == TimeInForce.Fok && fill.Value < order.LeavesQuantity.Value)
        {
            // All of it at once or none of it: a fill-or-kill order that cannot be filled whole is not filled at all.
            Close(order);
            Cancel(order);
            return;
        }

        if (fill.IsZero)
        {
            // Nothing to be had here. An immediate-or-cancel order does not wait, and neither does a market order
            // against a book that has run out. A market order working at a participation rate does wait: the bar it
            // arrived on had nothing left of its share, or it arrived between bars, and the next bar is its turn.
            if (!walking && (order.TimeInForce == TimeInForce.Ioc || (ExecutesAtMarket(order) && !participating)))
            {
                Close(order);
                Cancel(order);
            }
            else if (order.Type is OrderType.MarketToLimit or OrderType.Market && !_orders.Contains(order))
            {
                _orders.Add(order);
            }

            return;
        }

        if (!_host.CanFundFill(order, fill, _instrument.MakePrice(price), liquiditySide))
        {
            Close(order);
            Cancel(order);
            return;
        }

        // What becomes of what is left. A market order bounded by a book it has run out of never rests anywhere: it
        // takes what was on offer and gives up the rest, as a venue does. One bounded by a share of a bar's volume is
        // a different thing - the bound is a rate of participation over time, not a book - so it goes on working and
        // takes its share of the next bar, until it is filled or something cancels it. A market-to-limit order stays
        // either way: the remainder becomes a limit order at the price it got, which is the point of the type.
        bool whole = fill.Value >= order.LeavesQuantity.Value;
        bool givesUp = (cancelRemainder && fill.Value >= wanted)
            || (!walking && ((ExecutesAtMarket(order) && !participating) || order.TimeInForce == TimeInForce.Ioc));
        bool done = whole || givesUp;
        decimal? fillReferencePrice = _pendingFillReferences.Remove(order.ClientOrderId, out decimal close) ? close : null;
        if (done)
        {
            // The venue is finished with it either way: cleanup before the fill, as it has always been, so the fill
            // event is the last thing anyone sees of the order.
            Close(order);
        }
        else if (order.Type is OrderType.MarketToLimit or OrderType.Market && !_orders.Contains(order))
        {
            // A market order working at a participation rate has to be in the book to take its share of the next bar.
            _orders.Add(order);
        }

        if (fill.Value < wanted)
        {
            BoundedFills++;
            BoundedQuantity += fill.Value;
        }

        Take(pool, fill.Value);
        if (!done && liquiditySide == LiquiditySide.Maker && order.DisplayQuantity is { } display && display.Value > 0m)
        {
            decimal left = _displayLeft.GetValueOrDefault(order.ClientOrderId, display.Value) - fill.Value;
            if (left <= 0m)
            {
                RejoinQueue(order);
            }
            else
            {
                _displayLeft[order.ClientOrderId] = left;
            }
        }

        _host.OnFilled(order, fill, _instrument.MakePrice(price), liquiditySide, _now, fillReferencePrice);
        if (done && !whole && !order.IsClosed)
        {
            // Part of it went in and the rest never will: what a reduce-only order could not close, what an
            // immediate-or-cancel order could not take at once, what the book did not have for a market order.
            Cancel(order);
        }
    }

    /// <summary>The venue has no more to do with this order: it leaves the book and its working state goes with it.</summary>
    private void Close(Order order)
    {
        _orders.Remove(order);
        Cleanup(order);
    }

    private void Cancel(Order order) => _host.OnCanceled(order, _now);

    private decimal QuoteCost(decimal price) => _instrument.Multiplier.Value * (_instrument.IsInverse ? 1m : price);

    internal Quantity ContractsForQuote(decimal budget, decimal price)
    {
        Quantity none = Quantity.Zero(_instrument.SizePrecision);
        if (price <= 0m || budget <= 0m) { return none; }
        try
        {
            decimal unit = QuoteCost(price);
            decimal step = unit * _instrument.SizeIncrement.Value;
            if (step <= 0m) { return none; }
            // Divide a whole number of steps. A decimal quotient alone can round up across the boundary.
            return _instrument.MakeQuantity((budget - (budget % step)) / unit);
        }
        catch (OverflowException)
        {
            // Conversion failure takes the same rejection path as an unaffordable lot.
            return none;
        }
    }

    private decimal Spent(Order order) =>
        order.Events.OfType<OrderFilled>().Sum(fill => fill.LastQty.Value * QuoteCost(fill.LastPx.Value));

    private decimal RemainingBudget(Order order) =>
        _quoteBudgets.GetValueOrDefault(order.ClientOrderId, order.QuantityInBase ? order.InitEvent.Quantity.Value : order.Quantity.Value) - Spent(order);

    private bool ApplyConversion(Order order, decimal remaining, decimal price)
    {
        if (remaining <= 0m)
        {
            if (!order.FilledQuantity.IsZero)
            {
                Cancel(order);
            }
            else
            {
                string reason = price <= 0m ? "quote quantity cannot be converted without a price"
                    : string.Create(CultureInfo.InvariantCulture, $"quote quantity {order.LeavesQuantity} buys less than the size step {_instrument.SizeIncrement} at {price}");
                _host.OnRejected(order, reason, _now);
            }

            return false;
        }

        Quantity total = new(order.FilledQuantity.Value + remaining, _instrument.SizePrecision);
        if (order.FilledQuantity.IsZero || order.Quantity != total)
        {
            _host.OnQuoteConverted(order, total, _now);
        }

        return !order.IsClosed;
    }

    private bool Trigger(Order order)
    {
        _triggered.Add(order.ClientOrderId);
        _host.OnTriggered(order, _now);
        return !order.IsClosed && _orders.Contains(order);
    }

    private static bool ExecutesAtMarket(Order order) =>
        order.Type is OrderType.Market or OrderType.StopMarket or OrderType.TrailingStopMarket or OrderType.MarketIfTouched;

    private void Cleanup(Order order)
    {
        _quoteBudgets.Remove(order.ClientOrderId);
        _takingLimits.Remove(order.ClientOrderId);
        _displayLeft.Remove(order.ClientOrderId);
        _triggered.Remove(order.ClientOrderId);
        _trailingTriggers.Remove(order.ClientOrderId);
        _pendingActivation.Remove(order.ClientOrderId);
        _pendingFillReferences.Remove(order.ClientOrderId);
    }

    // ----- Trigger logic -----

    private decimal CurrentTrigger(Order order)
    {
        if (_trailingTriggers.TryGetValue(order.ClientOrderId, out decimal trailing))
        {
            return trailing;
        }

        return order.TriggerPrice?.Value ?? 0m;
    }

    private decimal? TriggerReference(OrderSide side, TriggerType triggerType) => triggerType switch
    {
        TriggerType.MarkPrice => _mark,
        TriggerType.IndexPrice => _index,
        TriggerType.LastPrice => _last,
        TriggerType.BidAsk => side == OrderSide.Buy ? _quotedAsk : _quotedBid,
        _ => side == OrderSide.Buy ? _ask ?? _last : _bid ?? _last,
    };

    private bool IsStopTriggered(OrderSide side, decimal trigger, TriggerType triggerType) =>
        TriggerReference(side, triggerType) is { } reference &&
        (side == OrderSide.Buy ? reference >= trigger : reference <= trigger);

    private bool IsTouched(OrderSide side, decimal trigger, TriggerType triggerType) =>
        TriggerReference(side, triggerType) is { } reference &&
        (side == OrderSide.Buy ? reference <= trigger : reference >= trigger);

    private bool Crosses(OrderSide side, decimal price)
    {
        decimal? opposite = side == OrderSide.Buy ? _ask : _bid;
        if (opposite is null)
        {
            return false;
        }

        return side == OrderSide.Buy ? price >= opposite.Value : price <= opposite.Value;
    }

    private decimal TargetPosition(Order order) =>
        _hedging ? _host.HedgePosition(order) : _host.NetPosition(_instrument.Id);

    private bool WouldReduce(Order order)
    {
        decimal net = TargetPosition(order);
        if (net == 0m)
        {
            return false;
        }

        return (net > 0m && order.IsSell) || (net < 0m && order.IsBuy);
    }

    // ----- Trailing stops -----

    private void InitializeTrailing(Order order)
    {
        if (ActivationPriceOf(order) is { } activation && !_pendingActivation.ContainsKey(order.ClientOrderId) && !IsTouched(order.Side, activation, order.TriggerType))
        {
            _pendingActivation[order.ClientOrderId] = activation;
            return;
        }

        decimal? reference = TriggerReference(order.Side, order.TriggerType);
        decimal trigger;
        if (order.TriggerPrice is { } supplied)
        {
            trigger = supplied.Value;
        }
        else if (reference is { } basis)
        {
            decimal offset = TrailingOffsetValue(order, basis);
            trigger = order.IsBuy ? basis + offset : basis - offset;
        }
        else
        {
            return;
        }

        if (order is TrailingStopMarketOrder market) { market.Activate(); }
        if (order is TrailingStopLimitOrder trailingLimit) { trailingLimit.Activate(); }
        trigger = _instrument.MakePrice(trigger).Value;
        _trailingTriggers[order.ClientOrderId] = trigger;
        if (order.TriggerPrice is null || (order is TrailingStopLimitOrder && order.Price is null))
        {
            Price? price = order is TrailingStopLimitOrder limit ? TrailingLimit(limit, trigger) : order.Price;
            _host.OnUpdated(order, order.Quantity, price, _instrument.MakePrice(trigger), _now);
        }
    }

    private Price TrailingLimit(TrailingStopLimitOrder order, decimal trigger)
    {
        decimal offset = order.TrailingOffsetType switch
        {
            TrailingOffsetType.BasisPoints => trigger * order.LimitOffset / Scales.BasisPoints,
            TrailingOffsetType.Ticks => Tick * order.LimitOffset,
            _ => order.LimitOffset,
        };
        return _instrument.MakePrice(order.IsBuy ? trigger + offset : trigger - offset);
    }

    /// <summary>
    /// True while a trailing order waits for its activation price: it neither trails nor triggers before the market
    /// reaches that price, and when it does, the trail starts from there rather than from where the order was placed.
    /// </summary>
    private bool AwaitingActivation(Order order)
    {
        if (!_pendingActivation.TryGetValue(order.ClientOrderId, out decimal activation))
        {
            return false;
        }

        if (!IsTouched(order.Side, activation, order.TriggerType))
        {
            return true;
        }

        _pendingActivation.Remove(order.ClientOrderId);
        InitializeTrailing(order);
        return false;
    }

    private static decimal? ActivationPriceOf(Order order) => order switch
    {
        TrailingStopMarketOrder m => m.ActivationPrice?.Value,
        TrailingStopLimitOrder l => l.ActivationPrice?.Value,
        _ => null,
    };

    private void UpdateTrailing(Order order)
    {
        if (!_trailingTriggers.TryGetValue(order.ClientOrderId, out decimal trigger) || _triggered.Contains(order.ClientOrderId))
        {
            return;
        }

        decimal? reference = TriggerReference(order.Side, order.TriggerType);
        if (reference is null)
        {
            return;
        }

        decimal offset = TrailingOffsetValue(order, reference.Value);
        Price newTrigger = _instrument.MakePrice(order.IsBuy ? reference.Value + offset : reference.Value - offset);
        decimal candidate = newTrigger.Value;
        bool improved = order.IsBuy ? candidate < trigger : candidate > trigger;
        if (!improved)
        {
            return;
        }

        _trailingTriggers[order.ClientOrderId] = candidate;
        Price? newPrice = order is TrailingStopLimitOrder limit ? TrailingLimit(limit, candidate) : null;
        _host.OnUpdated(order, order.Quantity, newPrice ?? order.Price, newTrigger, _now);
    }

    private decimal TrailingOffsetValue(Order order, decimal basis)
    {
        (decimal offset, TrailingOffsetType type) = order switch
        {
            TrailingStopMarketOrder m => (m.TrailingOffset, m.TrailingOffsetType),
            TrailingStopLimitOrder l => (l.TrailingOffset, l.TrailingOffsetType),
            _ => (0m, TrailingOffsetType.Price),
        };

        return type switch
        {
            TrailingOffsetType.BasisPoints => basis * offset / Scales.BasisPoints,
            TrailingOffsetType.Ticks => offset * Tick,
            _ => offset,
        };
    }
}
