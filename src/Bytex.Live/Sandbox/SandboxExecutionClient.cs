using System.Text.Json.Serialization;
using Bytex.Backtest;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Microsoft.Extensions.Logging;

namespace Bytex.Live.Sandbox;

public sealed record SandboxExecutionClientConfig : ExecutionClientConfig
{
    public required string Venue { get; init; }

    public OmsType OmsType { get; init; } = OmsType.Netting;

    public AccountType AccountType { get; init; } = AccountType.Cash;

    public string? BaseCurrency { get; init; }

    /// <summary>Starting balances as "amount CURRENCY".</summary>
    public IReadOnlyList<string> StartingBalances { get; init; } = [];

    public decimal DefaultLeverage { get; init; } = 1m;

    public BarExecutionMode BarExecution { get; init; } = BarExecutionMode.OhlcPath;

    /// <summary>
    /// Match against the venue's own order book while the node is connected to it. A paper node is the step before a
    /// person risks money, and the question it is there to answer - would this have filled, and at what - is the one
    /// a book answers and quotes and bars do not. The book is live, free and already streaming; nothing is stored.
    /// <para>
    /// The node has to be receiving the book for this to do anything: ask for it with the instrument's depth
    /// subscription, or set <see cref="SubscribeOrderBook"/> and the venue asks for itself.
    /// </para>
    /// </summary>
    public bool MatchAgainstBook { get; init; } = true;

    /// <summary>
    /// Ask the data client for the book of every instrument this venue holds, rather than waiting for something else
    /// to ask. On by default with <see cref="MatchAgainstBook"/>, because a venue that matches against a book nobody
    /// subscribed to is a venue that quietly goes on matching against quotes.
    /// </summary>
    public bool SubscribeOrderBook { get; init; } = true;

    /// <summary>How deep a book to ask for. Zero asks the venue for as much as it will give.</summary>
    public int BookDepth { get; init; }

    /// <summary>What kind of book to ask for: L2 is what venues stream and what matching needs.</summary>
    public BookType BookType { get; init; } = BookType.L2;

    public decimal ProbFillOnLimit { get; init; } = 1m;

    public decimal ProbSlippage { get; init; }

    public TimeSpan Latency { get; init; } = TimeSpan.Zero;

    /// <summary>How fills are charged: null or venue mode = the instrument's stored maker and taker rates.</summary>
    public Bytex.Core.Model.FeeSettings? Fees { get; init; }

    /// <summary>What the simulated venue held when the node was last stopped; null starts it flat with no orders.</summary>
    public SandboxRestoreConfig? Restore { get; init; }
}

/// <summary>
/// The state a simulated venue starts from after a restart. Balances are not part of it: they go in
/// <see cref="SandboxExecutionClientConfig.StartingBalances"/>. On a cash account a position is a balance too, so
/// <see cref="Positions"/> is for margin accounts only.
/// </summary>
public sealed record SandboxRestoreConfig
{
    public IReadOnlyList<SandboxRestoredPosition> Positions { get; init; } = [];

    public IReadOnlyList<SandboxRestoredOrder> Orders { get; init; } = [];
}

public sealed record SandboxRestoredPosition
{
    public required string MarketKey { get; init; }

    public required PositionSide Side { get; init; }

    public required decimal Quantity { get; init; }

    public required decimal AvgPx { get; init; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal PositionId? PositionId { get; init; }
}

public sealed record SandboxRestoredOrder
{
    public required string ClientOrderId { get; init; }

    public required string MarketKey { get; init; }

    public required OrderSide Side { get; init; }

    /// <summary>Limit, StopMarket, StopLimit, MarketIfTouched, LimitIfTouched, TrailingStopMarket or TrailingStopLimit.</summary>
    public required OrderType Type { get; init; }

    /// <summary>What is still to be filled.</summary>
    public required decimal Quantity { get; init; }

    public decimal? Price { get; init; }

    public decimal? TriggerPrice { get; init; }

    public TimeInForce TimeInForce { get; init; } = TimeInForce.Gtc;

    // Preserve the public configuration contract and the durable digest of pre-GTD documents.
    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal UnixNanos? ExpireTime { get; init; }


    /// <summary>Trailing orders only: the distance the trigger keeps from the price.</summary>
    public decimal? TrailingOffset { get; init; }

    public TrailingOffsetType TrailingOffsetType { get; init; } = TrailingOffsetType.Price;

    public bool ReduceOnly { get; init; }

    public bool PostOnly { get; init; }

    /// <summary>Orders cancelled when this one fills: the other leg of a stop and target pair.</summary>
    public IReadOnlyList<string> LinkedOrderIds { get; init; } = [];

    /// <summary>The tags the order carried, such as "node:protect", so a supervisor still sees what placed it.</summary>
    public IReadOnlyList<string> Tags { get; init; } = [];
}

/// <summary>
/// Executes orders against a simulated venue fed by the live market data flowing through the tradingRuntime.
/// Data clients for the same venue provide the prices; this client provides the fills.
/// </summary>
public sealed partial class SandboxExecutionClient : ExecutionClientBase, IMatchingReport
{
    private readonly SimulatedExchange _exchange;
    private readonly BacktestExecutionClient _inner;
    private readonly List<(string Topic, Action<object> Handler)> _subscriptions = new();
    private readonly SandboxRestoreConfig? _restore;
    private readonly SandboxExecutionClientConfig _config;
    private readonly HashSet<MarketKey> _bookRequested = new();
    private readonly object _restoreLock = new();
    private readonly List<RestoredOrder> _awaitingOwner = new();
    private readonly List<(OrderStatusReport Order, FillReport Fill)> _openingFills = new();
    private bool _accountInitialized;
    private bool _restored;
    private readonly string _dueTimer = $"sandbox-commands-{Guid.NewGuid():N}";
    private UnixNanos? _scheduled;
    private long _timerGeneration;
    private UnixNanos? _marketAfter;
    private readonly Dictionary<MarketKey, OrderBook> _freshBooks = new();
    private readonly Dictionary<MarketKey, QuoteTick> _freshQuotes = new();
    private readonly Dictionary<MarketKey, (long Bid, long Ask)> _recoveryQuoteVersions = new();
    private readonly Dictionary<MarketKey, (OrderBook Book, int Updates)> _seenBookUpdates = new();
    private readonly Dictionary<MarketKey, QuoteTick> _matchedQuotes = new();
    private readonly Dictionary<MarketKey, (long Bid, long Ask)> _appliedQuoteVersions = new();
    private readonly Dictionary<CandleSeries, UnixNanos> _providerCloses = new();
    private readonly Dictionary<MarketKey, UnixNanos> _lastTicks = new();
    private readonly HashSet<MarketKey> _freshBars = new();
    private readonly Dictionary<MarketKey, (bool Book, long Revision)> _recoveryTouches = new();

    // Indicators retain their history. Only the executable venue loses its previous prices.
    internal void RequireFreshMarket()
    {
        _marketAfter = Services.Clock.Timestamp;
        _freshBooks.Clear();
        _freshQuotes.Clear();
        _recoveryQuoteVersions.Clear();
        _appliedQuoteVersions.Clear();
        _matchedQuotes.Clear();
        _freshBars.Clear();
        _cleanupBars.Clear();
        _cleanupTouches.Clear();
        _recoveryBarTimes.Clear();
        _recoveryReduction = null;
        _providerCloses.Clear();
        _lastTicks.Clear();
        _seenBookUpdates.Clear();
        _recoveryTouches.Clear();
        foreach (MarketKey id in _exchange.Instruments.Keys)
        {
            if (Services.Cache.OrderBook(id) is { } book) { _seenBookUpdates[id] = (book, book.UpdateCount); }
        }
        _exchange.ForgetMarket();
    }

    private OrderBook? CurrentBook(MarketKey id) =>
        _marketAfter is null ? Services.Cache.OrderBook(id) : _freshBooks.GetValueOrDefault(id);

    private QuoteTick? CurrentQuote(MarketKey id) =>
        _marketAfter is null ? Services.Cache.QuoteTick(id) : _freshQuotes.TryGetValue(id, out var quote) ? quote : null;

    public SandboxExecutionClient(ClientId clientId, SandboxExecutionClientConfig config, TradingRuntimeServices services)
        : base(clientId, new Venue(config.Venue), new AccountId($"{config.Venue}-SANDBOX"), config.AccountType,
            config.BaseCurrency is null ? null : Currency.FromCode(config.BaseCurrency), config.OmsType, services)
    {
        ArgumentNullException.ThrowIfNull(config);
        SimulatedVenueConfig venueConfig = new()
        {
            Venue = new Venue(config.Venue),
            HostAccountId = AccountId,
            OmsType = config.OmsType,
            AccountType = config.AccountType,
            BaseCurrency = config.BaseCurrency is null ? null : Currency.FromCode(config.BaseCurrency),
            StartingBalances = config.StartingBalances.Select(Money.Parse).ToList(),
            DefaultLeverage = config.Leverage ?? config.DefaultLeverage,
            BarExecution = config.BarExecution,
            LiveBook = config.MatchAgainstBook,
            FillModel = new FillModel(config.ProbFillOnLimit, 1m, config.ProbSlippage),
            FeeModel = FeeModel.From(config.Fees),
            LatencyModel = config.Latency == TimeSpan.Zero ? LatencyModel.Zero : LatencyModel.Uniform(config.Latency),
        };
        _exchange = new SimulatedExchange(venueConfig, services);
        _inner = new BacktestExecutionClient(_exchange, services);
        _restore = config.Restore;
        _config = config;
    }

    public SimulatedExchange Exchange => _exchange;

    /// <inheritdoc />
    public IReadOnlyList<MatchingAgainst> Matching()
    {
        List<MatchingAgainst> rows = new();
        foreach (MarketKey id in _exchange.Instruments.Keys)
        {
            rows.Add(new MatchingAgainst(id, Against(id), _config.MatchAgainstBook, _bookRequested.Contains(id)));
        }

        return rows;
    }

    /// <summary>
    /// The best thing this venue has for an instrument right now - not what it was told to want. A book it was told
    /// to match against but has not been sent is quotes, and saying "book" there would be a promise the fills do not
    /// keep.
    /// </summary>
    private string Against(MarketKey marketKey)
    {
        if (_config.MatchAgainstBook && CurrentBook(marketKey) is { UpdateCount: > 0 } book &&
            (book.BestBidPrice is not null || book.BestAskPrice is not null))
        {
            return MatchingAgainst.Book;
        }

        if (CurrentQuote(marketKey) is not null)
        {
            return MatchingAgainst.Quotes;
        }

        bool bars = _marketAfter is null ? Services.Cache.CandleSeriesDefinitions().Any(b => b.MarketKey == marketKey) : _freshBars.Contains(marketKey);
        return bars ? MatchingAgainst.Bars : MatchingAgainst.Nothing;
    }

    public override Task ConnectAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (IsConnected) { return Task.CompletedTask; }

        // Relay the inner client's events through this client's sink.
        _inner.AttachSink(new RelaySink(this));

        foreach (Instrument instrument in Services.Cache.Instruments(Venue))
        {
            RegisterInstrument(instrument);
        }

        if (!_durableReady) { RestoreCheckpoint(); }
        RestoreVenueState();
        if (_restored) { RequireFreshMarket(); }
        if (_durable is not null)
        {
            // Held orders and their local amendments never pass through the venue relay.
            Subscribe(Topics.AllOrderEvents, message =>
            {
                if (message is OrderEvent e && e.MarketKey.Venue == Venue &&
                    (e is OrderEmulated || e is OrderUpdated or OrderCanceled or OrderExpired &&
                        Services.Cache.Order(e.ClientOrderId) is { VenueOrderId: null } held &&
                        held.Events.Any(item => item is OrderEmulated)))
                {
                    SaveCheckpoint();
                }
            });
        }

        Subscribe($"data.funding.{Venue}.*", m => OnMarketData((IData)m));
        Subscribe($"data.mark.{Venue}.*", m => OnMarketData((IData)m));
        Subscribe($"data.index.{Venue}.*", m => OnMarketData((IData)m));
        Subscribe($"data.quotes.{Venue}.*", m => OnMarketData((IData)m));
        Subscribe($"data.trades.{Venue}.*", m => OnMarketData((IData)m));
        Subscribe(Topics.AllBars, m =>
        {
            if (m is Bar bar && bar.CandleSeries.MarketKey.Venue == Venue)
            {
                OnMarketData(bar);
            }
        });
        Subscribe($"data.instrument.{Venue}.*", m =>
        {
            AddInstrument((Instrument)m);
        });

        if (_config.MatchAgainstBook)
        {
            // The book arrives as deltas and snapshots; what a venue matches against is the book they were applied
            // to, which the cache keeps. The backtest engine takes the same route, so a paper fill and a backtest
            // fill come out of the same matching against the same thing.
            Subscribe($"data.book.deltas.{Venue}.*", OnBook);
            Subscribe($"data.book.depth.{Venue}.*", OnBook);
            Subscribe($"data.book.snapshots.{Venue}.*", OnBook);
        }

        foreach (Instrument instrument in Services.Cache.Instruments(Venue))
        {
            ActivateMarket(instrument);
        }

        if (!_accountInitialized)
        {
            _exchange.InitializeAccount();
            _accountInitialized = true;
        }

        NotifyConnected();
        ScheduleCommands();
        return Task.CompletedTask;
    }

    // The venue gets its position back here. The engine gets it the way it would from a real venue, through the mass
    // status it reconciles with at start: the position as the fill that opened it, the orders as open orders. An instrument
    // named in the restore has to be loaded by then; starting flat instead would be a lie, so the start fails.
    private void RestoreVenueState()
    {
        if (_restore is null || _restored)
        {
            return;
        }

        // Stage the whole restore before exposing a position, allocating
        // venue IDs or subscribing to market data. A retry starts cleanly.
        List<(OrderStatusReport Order, FillReport Fill)> fills = [];
        List<RestoredOrder> orders = [];
        HashSet<MarketKey> markets = [];
        HashSet<PositionId> legIds = [];
        HashSet<ClientOrderId> ids = [];
        UnixNanos now = Services.Clock.Timestamp;
        foreach (SandboxRestoredPosition p in _restore.Positions)
        {
            Instrument instrument = RestoredInstrument(p.MarketKey, "position");
            if (p.Side is not (PositionSide.Long or PositionSide.Short) || p.Quantity <= 0m)
            {
                throw new InvalidOperationException($"Restored position on {p.MarketKey} needs side Long or Short and a quantity above zero.");
            }

            if (p.PositionId is { } leg && (_config.OmsType != OmsType.Hedging || !legIds.Add(leg)))
            {
                throw new InvalidOperationException("A named sandbox position requires a unique hedge leg identity.");
            }

            OrderSide side = p.Side == PositionSide.Long ? OrderSide.Buy : OrderSide.Sell;
            Quantity quantity = instrument.MakeQuantity(p.Quantity);
            // A weighted cost can lie between ticks. Only actionable order
            // prices must be aligned with the instrument's price increment.
            Price price = Price.FromDecimal(p.AvgPx);
            if (_config.AccountType == AccountType.Cash)
            {
                throw new InvalidOperationException($"Venue {Venue} has a cash account. Restore the base currency through the starting balances.");
            }
            if (quantity.IsZero || price.Value <= 0m
                || !markets.Add(instrument.Id) || _exchange.NetPosition(instrument.Id) != 0m)
            {
                throw new InvalidOperationException($"Cannot restore a unique margin position with positive price and size on {instrument.Id}.");
            }

            VenueOrderId venueOrderId = new($"V-RESTORED-{instrument.Id.Symbol}");
            OrderStatusReport order = new(AccountId, instrument.Id, new ClientOrderId($"RESTORED-{instrument.Id.Symbol}"), venueOrderId, side, OrderType.Market, TimeInForce.Gtc,
                OrderStatus.Filled, quantity, quantity, now, now, now, Guid.NewGuid(), AvgPx: price.Value);
            FillReport fill = new(AccountId, instrument.Id, venueOrderId, new TradeId($"T-RESTORED-{instrument.Id.Symbol}"), side, quantity, price,
                Money.Zero(instrument.SettlementCurrency), LiquiditySide.None, now, now, Guid.NewGuid(), order.ClientOrderId, p.PositionId);
            fills.Add((order, fill));
        }

        foreach (SandboxRestoredOrder o in _restore.Orders)
        {
            Instrument instrument = RestoredInstrument(o.MarketKey, "order " + o.ClientOrderId);
            bool trailing = o.Type is OrderType.TrailingStopMarket or OrderType.TrailingStopLimit;
            bool needsPrice = o.Type is OrderType.Limit or OrderType.StopLimit or OrderType.LimitIfTouched or OrderType.TrailingStopLimit;
            bool needsTrigger = trailing || o.Type is OrderType.StopMarket or OrderType.StopLimit or OrderType.MarketIfTouched or OrderType.LimitIfTouched;
            bool restsAtTheBell = o.Type is OrderType.Market or OrderType.MarketToLimit && o.TimeInForce is TimeInForce.AtTheOpen or TimeInForce.AtTheClose;
            if ((o.PostOnly && !needsPrice) || o.LinkedOrderIds is null || o.LinkedOrderIds.Any(string.IsNullOrWhiteSpace))
            {
                throw new InvalidOperationException($"Invalid post-only instruction or linked order for {o.ClientOrderId}.");
            }
            if (o.TimeInForce is TimeInForce.Ioc or TimeInForce.Fok || (!needsPrice && !needsTrigger && !restsAtTheBell))
            {
                throw new InvalidOperationException($"Restored order {o.ClientOrderId} is a {o.Type} with time in force {o.TimeInForce}, which does not rest at a venue, so there is nothing to restore.");
            }

            if (o.TimeInForce == TimeInForce.Gtd ? o.ExpireTime is null || o.ExpireTime <= now : o.ExpireTime is not null)
            {
                throw new InvalidOperationException($"Restored order {o.ClientOrderId} requires a future expireTime for GTD only.");
            }

            if (o.Quantity <= 0m || (needsPrice && o.Price is not > 0m) || (needsTrigger && o.TriggerPrice is not > 0m))
            {
                throw new InvalidOperationException($"Restored order {o.ClientOrderId} ({o.Type}) needs a quantity above zero{(needsPrice ? ", a price" : "")}{(needsTrigger ? ", the trigger price it had reached" : "")}.");
            }

            if (trailing && o.TrailingOffset is not > 0m)
            {
                throw new InvalidOperationException($"Restored order {o.ClientOrderId} is a {o.Type} and needs its trailingOffset, or it would stop trailing.");
            }

            Quantity quantity = instrument.MakeQuantity(o.Quantity);
            ClientOrderId clientId = new(o.ClientOrderId);
            if (quantity.IsZero || !ids.Add(clientId) || o.Side is not (OrderSide.Buy or OrderSide.Sell))
            {
                throw new InvalidOperationException($"Invalid restored size, side or duplicate order {clientId}.");
            }
            Price? price = needsPrice ? instrument.MakePrice(o.Price!.Value) : null;
            Price? trigger = needsTrigger ? instrument.MakePrice(o.TriggerPrice!.Value) : null;
            if (price is { Value: <= 0m } || trigger is { Value: <= 0m })
            {
                throw new InvalidOperationException($"Restored order {clientId} must have positive prices after rounding to the market tick.");
            }

            OrderStatusReport report = new(AccountId, instrument.Id, clientId, default, o.Side, o.Type, o.TimeInForce,
                OrderStatus.Accepted, quantity, instrument.MakeQuantity(0m), now, now, now, Guid.NewGuid(),
                Price: price, TriggerPrice: trigger, ExpireTime: o.ExpireTime,
                TrailingOffset: o.TrailingOffset, TrailingOffsetType: o.TrailingOffsetType,
                PostOnly: o.PostOnly, ReduceOnly: o.ReduceOnly, Tags: o.Tags);
            orders.Add(new RestoredOrder(report, o.LinkedOrderIds.Select(id => new ClientOrderId(id)).ToList()));
        }

        // Validate against the entire batch so forward references are valid.
        foreach (var restored in orders)
        {
            if (restored.Linked.Any(id => id == restored.Report.ClientOrderId || !ids.Contains(id)))
            {
                throw new InvalidOperationException($"Restored order {restored.Report.ClientOrderId} has a missing or self-referencing sibling.");
            }
        }

        foreach (var (_, fill) in fills)
        {
            decimal size = fill.OrderSide == OrderSide.Buy ? fill.LastQty.Value : -fill.LastQty.Value;
            _exchange.RestorePosition(fill.MarketKey, size, fill.LastPx.Value, fill.VenuePositionId);
        }
        _openingFills.AddRange(fills);
        foreach (RestoredOrder order in orders)
        {
            _awaitingOwner.Add(order with { Report = order.Report with { VenueOrderId = _exchange.NextVenueOrderId() } });
        }
        _restored = true;

        Log.LogInformation("Restored {Positions} positions and {Orders} resting orders at simulated venue {Venue}", _restore.Positions.Count, _restore.Orders.Count, Venue);
    }

    private Instrument RestoredInstrument(string marketKey, string what)
    {
        MarketKey id = Core.Model.Identifiers.MarketKey.Parse(marketKey);
        return _exchange.Instruments.TryGetValue(id, out Instrument? instrument)
            ? instrument
            : throw new InvalidOperationException($"Cannot restore {what}: instrument {marketKey} is not loaded for venue {Venue}. Load it before the execution client connects.");
    }

    // A restored order has to be the very object the engine's cache holds, because the matching engine reads an order's
    // state from it. That object exists once the engine has reconciled the mass status, so the order goes to the matching
    // engine from then on: before any market data is matched and before any command is carried out.
    private void HandOverRestoredOrders()
    {
        lock (_restoreLock)
        {
            if (_awaitingOwner.Count == 0)
            {
                return;
            }

            bool restoredOpen = false;
            foreach (RestoredOrder restored in _awaitingOwner.ToList())
            {
                Order? order = Services.Cache.Order(restored.Report.ClientOrderId!.Value);
                if (order is null)
                {
                    continue;
                }

                _awaitingOwner.Remove(restored);
                if (!order.IsClosed)
                {
                    _exchange.RestoreOrder(order, restored.Report.VenueOrderId, restored.Linked);
                    restoredOpen = true;
                }
            }
            // RestoreOrder reserves funds without a fill. Publish the resulting
            // balance once, after all reservations in this handover are in place.
            if (restoredOpen) { _exchange.InitializeAccount(); }
        }
    }

    private sealed record RestoredOrder(OrderStatusReport Report, IReadOnlyList<ClientOrderId> Linked);

    /// <summary>
    /// Where the sandbox venue sits among the subscribers of market data: above the strategies, so what it matches on
    /// a tick is published before a strategy reacts to the same tick.
    /// </summary>
    private const int DataPriority = 10;

    private void Subscribe(string topic, Action<object> handler)
    {
        Services.MessageBus.Subscribe(topic, handler, priority: DataPriority);
        _subscriptions.Add((topic, handler));
    }

    private void AddInstrument(Instrument instrument)
    {
        if (RegisterInstrument(instrument))
        {
            ActivateMarket(instrument);
            SaveCheckpoint();
        }
    }

    private bool RegisterInstrument(Instrument instrument)
    {
        if (_exchange.Instruments.ContainsKey(instrument.Id)) { return false; }
        _exchange.AddInstrument(instrument);
        _durableMetadata = null;
        return true;
    }

    private bool SeenBook(MarketKey id, OrderBook book) =>
        _seenBookUpdates.TryGetValue(id, out var seen) && ReferenceEquals(seen.Book, book) && seen.Updates == book.UpdateCount;

    private void ActivateMarket(Instrument instrument)
    {
        AskForTheBook(instrument.Id);
        if (!RecoveryCloseOnly)
        {
            // Market data may already be cached when this venue connects or registers the instrument.
            if (_config.MatchAgainstBook && CurrentBook(instrument.Id) is { UpdateCount: > 0 } book
                && (book.BestBidPrice is not null || book.BestAskPrice is not null))
            {
                if (SeenBook(instrument.Id, book)) { return; }
                _seenBookUpdates[instrument.Id] = (book, book.UpdateCount);
                _exchange.ProcessOrderBook(book, Services.Clock.Timestamp);
            }
            else if (CurrentQuote(instrument.Id) is { } quote)
            {
                // A reconnect is not a new supply of previously matched liquidity.
                if (_matchedQuotes.TryGetValue(instrument.Id, out var seen)
                    && (seen with { CreatedTime = quote.CreatedTime }) == quote) { return; }
                _matchedQuotes[instrument.Id] = quote;
                _exchange.ProcessQuoteTick(quote);
            }
        }
    }

    /// <summary>
    /// Matches the venue against the book the cache has maintained for an instrument. Called for every book event the
    /// node receives; nothing happens when the cache has no book for it yet, which is the moment before the first
    /// snapshot arrives.
    /// </summary>
    private void OnBook(object message)
    {
        if (message is OrderBookDelta delta)
        {
            message = new OrderBookDeltas(delta.MarketKey, [delta], delta.Flags, delta.Sequence, delta.EventTime, delta.CreatedTime);
        }
        MarketKey? market = message switch
        {
            OrderBookDeltas changes => changes.MarketKey,
            OrderBook snapshot => snapshot.MarketKey,
            _ => null,
        };
        if (market is not { } id || Services.Cache.OrderBook(id) is not { } book) { return; }
        if (message is OrderBook && SeenBook(id, book)) { return; }
        _seenBookUpdates[id] = (book, book.UpdateCount);
        if (_marketAfter is { } cutoff)
        {
            // Periodic snapshots republish the shared book. A new bid delta alone does not
            // make the opposite side fresh. Only accept snapshots from an actual depth update.
            if (_durable != null && !_durableReady) { return; }
            if (!_freshBooks.TryGetValue(id, out var fresh)) { fresh = new(id, book.BookType); }
            if (message is OrderBookDeltas deltas)
            {
                if (deltas.Deltas.Count == 0 || deltas.EventTime <= cutoff || deltas.EventTime < fresh.TsLast ||
                    deltas.Deltas.Any(d => d.MarketKey != id || d.EventTime <= cutoff || d.EventTime < fresh.TsLast))
                {
                    return;
                }
                // Without a complete image an unchanged better level may be missing.
                if (!_freshBooks.ContainsKey(id) && deltas.Deltas[0].Action != BookAction.Clear &&
                    !deltas.Flags.HasFlag(RecordFlags.Snapshot))
                {
                    return;
                }
                fresh.Apply(deltas);
            }
            else
            {
                if (!ReferenceEquals(book, message) || book.TsLast <= cutoff || book.TsLast < fresh.TsLast)
                {
                    return;
                }
                fresh.Apply(new OrderBookDepth(id, book.Bids().ToArray(), book.Asks().ToArray(),
                    RecordFlags.Snapshot, book.Sequence, book.TsLast, book.TsLast));
            }
            _freshBooks[id] = book = fresh;
        }
        if (RecoveryCloseOnly || _durable != null && !_durableReady) { return; }
        HandOverRestoredOrders();
        _exchange.ProcessOrderBook(book, Services.Clock.Timestamp);
        SaveChangedCheckpoint();
    }

    /// <summary>
    /// Asks the data client for an instrument's book, so a venue told to match against one is not left matching
    /// against quotes because nobody else happened to want depth.
    /// </summary>
    private void AskForTheBook(MarketKey marketKey)
    {
        if (!_config.MatchAgainstBook || !_config.SubscribeOrderBook || !_bookRequested.Add(marketKey))
        {
            return;
        }

        Services.MessageBus.Send(
            Endpoints.MarketDataServiceExecute,
            new SubscribeOrderBookDeltas(marketKey, _config.BookType, _config.BookDepth, null, Guid.NewGuid(), Services.Clock.Timestamp));
        Log.LogInformation("Asked {Venue} for the book of {MarketKey}: this node's paper venue matches against it", Venue, marketKey);
    }

    private void OnMarketData(IData data)
    {
        if (_durable != null && !_durableReady) { return; }
        if (_marketAfter is { } cutoff)
        {
            if (data.EventTime <= cutoff) { return; }
            if (data is QuoteTick touch)
            {
                if (_freshQuotes.TryGetValue(touch.MarketKey, out var previous) && touch.EventTime < previous.EventTime) { return; }
                if (RecoveryCloseOnly)
                {
                    // Local receipt time does not create liquidity. Track the executable
                    // sides separately so an ask revision cannot replenish a consumed bid.
                    var versions = _recoveryQuoteVersions.GetValueOrDefault(touch.MarketKey);
                    bool newTime = versions == default || touch.EventTime != previous.EventTime;
                    if (newTime || touch.Bid != previous.Bid || touch.BidSize != previous.BidSize) { versions.Bid++; }
                    if (newTime || touch.Ask != previous.Ask || touch.AskSize != previous.AskSize) { versions.Ask++; }
                    _recoveryQuoteVersions[touch.MarketKey] = versions;
                }
                _freshQuotes[touch.MarketKey] = touch;
            }
            if (data is Bar candle)
            {
                // A timer can publish a pre-pause trade after the cutoff, then carry its close
                // through empty intervals. Keep those bars for indicators, never for fills.
                var series = candle.CandleSeries;
                if (series.Spec.IsTimeAggregated &&
                    ((series.IsComputed && candle.Volume.IsZero) || candle.EventTime.AddNanos(-series.Spec.IntervalNanos) < cutoff))
                {
                    return;
                }
                _freshBars.Add(series.MarketKey);
            }
        }
        if (data is Bar final)
        {
            var stream = final.CandleSeries;
            if (final.IsRevision) { return; }
            if (stream.IsProvider)
            {
                if (_providerCloses.TryGetValue(stream, out var latest) && final.EventTime <= latest) { return; }
                _providerCloses[stream] = final.EventTime;
            }
            // Matching has already consumed ticks inside this interval. A completed OHLC path
            // cannot say which extremes preceded any order placed between those ticks.
            if (stream.Spec.IsTimeAggregated && _lastTicks.TryGetValue(stream.MarketKey, out var tick)
                && tick > final.EventTime.AddNanos(-stream.Spec.IntervalNanos)) { return; }
        }
        if (data is Bar close && close.CandleSeries.IsProvider)
        {
            MarketKey market = close.CandleSeries.MarketKey;
            if (!_cleanupBars.TryGetValue(market, out var previous) || close.EventTime > previous.EventTime)
            {
                _cleanupBars[market] = close;
                if (RecoveryCloseOnly && _recoveryReduction is { IsOpen: true } reduction &&
                    reduction.MarketKey == market && Services.Cache.OrdersOpen(Venue).All(o => ReferenceEquals(o, reduction)))
                {
                    ApplyRecoveryBar(market);
                    SaveChangedCheckpoint();
                }
            }
        }
        if (RecoveryCloseOnly) { return; }
        HandOverRestoredOrders();
        if (data.MarketKey is { } from)
        {
            // Belt for the ordering: whatever the state of the data client when this venue connected, an instrument
            // that is producing data is one whose book can be asked for now. Idempotent - the venue remembers what it
            // has already asked for.
            AskForTheBook(from);
        }

        if (data is QuoteTick or TradeTick && data.MarketKey is { } marketKey
            && (!_lastTicks.TryGetValue(marketKey, out var tickTime) || tickTime < data.EventTime))
        {
            _lastTicks[marketKey] = data.EventTime;
        }

        switch (data)
        {
            case MarkPriceUpdate mark:
                _exchange.ProcessReference(mark.MarketKey, TriggerType.MarkPrice, mark.Value, mark.EventTime);
                break;
            case IndexPriceUpdate index:
                _exchange.ProcessReference(index.MarketKey, TriggerType.IndexPrice, index.Value, index.EventTime);
                break;
            case FundingRateUpdate funding:
                _exchange.ProcessFundingRate(funding);
                break;
            case QuoteTick quote:
                _matchedQuotes[quote.MarketKey] = quote;
                _exchange.ProcessQuoteTick(quote);
                _cleanupTouches[quote.MarketKey] = ("quote", quote.EventTime.Value);
                break;
            case TradeTick trade:
                _exchange.ProcessTradeTick(trade);
                _cleanupTouches[trade.MarketKey] = ("trade", trade.EventTime.Value);
                break;
            case Bar bar:
                _exchange.ProcessBar(bar);
                _cleanupTouches[bar.CandleSeries.MarketKey] = ("bar", bar.EventTime.Value);
                break;
        }
        SaveChangedCheckpoint();
    }

    private void ScheduleCommands()
    {
        if (_config.Latency == TimeSpan.Zero || !IsConnected || _exchange.NextDueTime is not { } due || _scheduled == due)
        {
            return;
        }

        _scheduled = due;
        long generation = ++_timerGeneration;
        Services.Clock.SetTimeAlert(_dueTimer, due, _ =>
        {
            if (generation != _timerGeneration || !IsConnected) { return; }
            _scheduled = null;
            _exchange.ProcessDueCommands(Services.Clock.Timestamp);
            ScheduleCommands();
        });
    }

    public override Task DisconnectAsync(CancellationToken ct)
    {
        _timerGeneration++;
        if (_scheduled is not null)
        {
            Services.Clock.CancelTimer(_dueTimer);
            _scheduled = null;
        }
        foreach ((string topic, Action<object> handler) in _subscriptions)
        {
            Services.MessageBus.Unsubscribe(topic, handler);
        }

        _subscriptions.Clear();
        foreach (var market in _bookRequested.ToArray())
        {
            _bookRequested.Remove(market);
            Services.MessageBus.Send(Endpoints.MarketDataServiceExecute,
                new UnsubscribeOrderBookDeltas(market, null, Guid.NewGuid(), Services.Clock.Timestamp));
        }
        NotifyDisconnected("disconnect requested");
        return Task.CompletedTask;
    }

    public override async Task SubmitOrderAsync(SubmitOrder command, CancellationToken ct)
    {
        CheckDurableAdmission();
        HandOverRestoredOrders();
        if (RecoveryCloseOnly)
        {
            if (!RecoveryReady || !ReferenceEquals(_approvedReduction, command))
            {
                throw new InvalidOperationException("Only a recovery close can submit on this venue.");
            }
            _approvedReduction = null;
            // Do not match the retained orders on fresh market data before the authorized cancellation.
            if (Services.Cache.OrdersOpen(Venue).Any(order => order.ClientOrderId != command.Order.ClientOrderId))
            {
                throw new InvalidOperationException("Cancel outstanding orders before a recovery close.");
            }
            MarketKey market = command.Order.MarketKey;
            // Processing the same touch twice resets the matcher's consumed quantity. A retry
            // can use the remainder but must wait for new liquidity to replenish it.
            var source = CleanupLiquidityVersion(market)?.Source;
            if (source == "book" && CurrentBook(market) is { } book)
            {
                if (NewRecoveryTouch(market, (true, book.UpdateCount)))
                {
                    _exchange.ProcessOrderBook(book, Services.Clock.Timestamp);
                }
            }
            else if (source == "quote" && CurrentQuote(market) is { } quote)
            {
                var versions = _recoveryQuoteVersions[market];
                if (NewRecoveryTouch(market, (false, versions.Bid + versions.Ask)))
                {
                    var applied = _appliedQuoteVersions.GetValueOrDefault(market);
                    _exchange.ProcessQuoteTick(quote, preserveBid: applied.Bid == versions.Bid,
                        preserveAsk: applied.Ask == versions.Ask);
                    _appliedQuoteVersions[market] = versions;
                }
            }
            else if (source == "bar")
            {
                ApplyRecoveryBar(market);
            }
            else if (_config.MatchAgainstBook && CurrentBook(market) is { UpdateCount: > 0 } cleared)
            {
                // Invalidate any remaining liquidity from a previous partial reduction.
                _exchange.ProcessOrderBook(cleared, Services.Clock.Timestamp);
            }
            _recoveryReduction = command.Order;
        }
        await _inner.SubmitOrderAsync(command, ct).ConfigureAwait(false);
        ScheduleCommands();
        SaveCheckpoint();
    }

    private bool NewRecoveryTouch(MarketKey id, (bool Book, long Revision) touch)
    {
        if (_recoveryTouches.TryGetValue(id, out var previous) && previous == touch) { return false; }
        _recoveryTouches[id] = touch;
        return true;
    }

    public override async Task SubmitOrderListAsync(SubmitOrderList command, CancellationToken ct)
    {
        if (RecoveryCloseOnly) { throw new InvalidOperationException("A recovery close cannot modify or create orders."); }
        CheckDurableAdmission();
        HandOverRestoredOrders();
        await _inner.SubmitOrderListAsync(command, ct).ConfigureAwait(false);
        ScheduleCommands();
        SaveCheckpoint();
    }

    public override async Task ModifyOrderAsync(ModifyOrder command, CancellationToken ct)
    {
        if (RecoveryCloseOnly) { throw new InvalidOperationException("A recovery close cannot modify or create orders."); }
        CheckDurableAdmission();
        HandOverRestoredOrders();
        if (_durableIsHalted?.Invoke() == true)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                "TRADING_HALTED", Services.Clock.Timestamp);
            SaveCheckpoint();
            return;
        }
        await _inner.ModifyOrderAsync(command, ct).ConfigureAwait(false);
        ScheduleCommands();
        SaveCheckpoint();
    }

    public override async Task CancelOrderAsync(CancelOrder command, CancellationToken ct)
    {
        CheckDurableAdmission();
        HandOverRestoredOrders();
        await _inner.CancelOrderAsync(command, ct).ConfigureAwait(false);
        ScheduleCommands();
        SaveCheckpoint();
    }

    public override async Task CancelAllOrdersAsync(CancelAllOrders command, CancellationToken ct)
    {
        CheckDurableAdmission();
        HandOverRestoredOrders();
        await _inner.CancelAllOrdersAsync(command, ct).ConfigureAwait(false);
        ScheduleCommands();
        SaveCheckpoint();
    }

    // Everything is reported under this client's account, the one its order events carry. The fill that opened a restored
    // position is reported on every call: the engine knows a trade it has already applied by its id.
    public override async Task<ExecutionMassStatus?> GenerateMassStatusAsync(UnixNanos? since, CancellationToken ct)
    {
        ExecutionMassStatus? status = await _inner.GenerateMassStatusAsync(since, ct).ConfigureAwait(false);
        if (status is null)
        {
            return null;
        }

        List<OrderStatusReport> orders = status.OrderReports.Select(o => o with { AccountId = AccountId }).ToList();
        List<FillReport> fills = status.FillReports.Select(f => f with { AccountId = AccountId }).ToList();
        lock (_restoreLock)
        {
            orders.AddRange(_openingFills.Select(f => f.Order));
            fills.AddRange(_openingFills.Select(f => f.Fill));
            orders.AddRange(_awaitingOwner.Select(r => r.Report));
        }

        return status with
        {
            ClientId = ClientId,
            AccountId = AccountId,
            OrderReports = orders,
            FillReports = fills,
            PositionReports = status.PositionReports.Select(p => p with { AccountId = AccountId }).ToList(),
        };
    }

    private sealed class RelaySink : IExecutionClientSink
    {
        private readonly SandboxExecutionClient _owner;

        public RelaySink(SandboxExecutionClient owner) => _owner = owner;

        public void OnOrderEvent(Core.Model.Events.OrderEvent e)
        {
            _owner.Sink.OnOrderEvent(e with { AccountId = _owner.AccountId });
            _owner._checkpointRevision++;
        }

        public void OnAccountState(Core.Model.Events.AccountState state)
        {
            _owner.Sink.OnAccountState(state with { AccountId = _owner.AccountId });
            _owner._checkpointRevision++;
        }

        public void OnConnected(ClientId clientId)
        {
        }

        public void OnDisconnected(ClientId clientId, string reason)
        {
        }
    }
}

public sealed class SandboxExecutionClientFactory : IExecutionClientFactory
{
    public string Name => "SANDBOX";

    public Type ConfigType => typeof(SandboxExecutionClientConfig);

    public IExecutionClient Create(ClientId clientId, ExecutionClientConfig config, TradingRuntimeServices services) =>
        new SandboxExecutionClient(clientId, (SandboxExecutionClientConfig)config, services);
}
