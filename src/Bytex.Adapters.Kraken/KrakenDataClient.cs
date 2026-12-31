using System.Globalization;
using System.Text.Json;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Live.Network;
using Microsoft.Extensions.Logging;

namespace Bytex.Adapters.Kraken;

/// <summary>
/// The shapes of Kraken's spot socket, version 2, kept together because both clients speak it and because three of
/// them are worth stating once rather than twice.
/// </summary>
internal static class KrakenStream
{
    /// <summary>
    /// What keeps the socket alive. The venue answers <c>{"method":"ping"}</c> with a <c>pong</c> and publishes a
    /// <c>heartbeat</c> channel of its own; pinging is what proves the connection is still two-way rather than
    /// merely open.
    /// </summary>
    public const string PingMessage = """{"method":"ping"}""";

    /// <summary>The channel carrying best bid and ask, with their sizes.</summary>
    public const string TickerChannel = "ticker";

    /// <summary>The channel carrying matched trades.</summary>
    public const string TradeChannel = "trade";

    /// <summary>The channel carrying the order book, as a snapshot and then deltas.</summary>
    public const string BookChannel = "book";

    /// <summary>The channel carrying candles, which arrive close-stamped - see <c>KrakenDataClient</c>.</summary>
    public const string OhlcChannel = "ohlc";

    /// <summary>The book depth asked for. The venue offers 10, 25, 100, 500 and 1000; only the top is published.</summary>
    public const int BookDepth = 10;

    /// <summary>
    /// A subscribe or unsubscribe request. The private channels take a token here as well, which is why the token is
    /// a parameter rather than something the execution client writes its own message for.
    /// </summary>
    public static string Subscribe(object parameters, bool subscribe = true) =>
        JsonSerializer.Serialize(new
        {
            method = subscribe ? "subscribe" : "unsubscribe",
            @params = parameters,
            req_id = Random.Shared.Next(1, int.MaxValue),
        });
}

/// <summary>
/// Market data from Kraken spot: best bid and ask, matched trades, the top of a ten-level book and candles over the
/// socket; bars and recent trades over REST.
/// <para>
/// One thing about this platform decides the shape of this client. The venue serves public market data and private
/// data on two different hosts and refuses each on the other's, saying so in the error text - so this client only
/// ever opens the public one, and the execution client only ever opens the other. There is no connection that can
/// carry both.
/// </para>
/// <para>
/// The candles arrive CLOSE-stamped, which no other venue here does: the <c>ohlc</c> channel carries both
/// <c>interval_begin</c> and <c>timestamp</c>, and the second is the end of the interval the row covers. So a bar's
/// event time is read from the message rather than computed, and the interval is used only to notice when one candle
/// has given way to the next.
/// </para>
/// </summary>
public sealed class KrakenDataClient : DataClientBase
{
    /// <summary>How long after a candle's end the client waits for late updates before it calls the candle closed.</summary>
    private static readonly TimeSpan _closeGrace = TimeSpan.FromSeconds(2);

    private readonly KrakenDataClientConfig _config;
    private readonly KrakenHttp _http;
    private readonly KrakenInstrumentProvider _instruments;
    private readonly Dictionary<string, object> _subscriptions = new(StringComparer.Ordinal);
    private readonly Dictionary<CandleSeries, Candle> _forming = new();
    private readonly Dictionary<MarketKey, Book> _books = new();
    private ulong _bookSequence;
    private readonly object _gate = new();
    private WebSocketClient? _ws;
    private CancellationTokenSource? _closer;

    // The venue takes one ohlc interval per symbol on a connection. The first stays with everything else, on lane
    // zero; each further interval of the same symbol is carried on a connection of its own.
    private readonly Dictionary<string, (MarketKey Market, int Lane)> _candleLanes = new(StringComparer.Ordinal);
    private readonly Dictionary<int, WebSocketClient> _candleSockets = new();
    private readonly HashSet<WebSocketClient> _opened = new();

    private sealed record Candle(long CloseNanos, decimal Open, decimal High, decimal Low, decimal Close, decimal Volume);

    /// <summary>
    /// The best of each side of one instrument's book. The venue sends the book as a snapshot and then as deltas
    /// that touch only the levels that moved, so a quote taken straight off a delta would report whatever level
    /// happened to change as though it were the top.
    /// </summary>
    private sealed class Book
    {
        public SortedDictionary<decimal, decimal> Bids { get; } = new(Comparer<decimal>.Create((a, b) => b.CompareTo(a)));

        public SortedDictionary<decimal, decimal> Asks { get; } = new();
    }

    public KrakenDataClient(ClientId clientId, KrakenDataClientConfig config, TradingRuntimeServices services)
        : base(clientId, KrakenVenue.Venue, services)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        if (_config.ProductType != KrakenProductType.Spot)
        {
            throw new ArgumentException(
                $"This client serves Kraken's spot platform and the configuration says {_config.ProductType}. "
                + "The futures platform is KrakenFuturesDataClient.",
                nameof(config));
        }

        _http = new KrakenHttp(config, Log);
        _instruments = new KrakenInstrumentProvider(_http, config.InstrumentProvider, Log);
    }

    public KrakenInstrumentProvider Instruments => _instruments;

    public override async Task ConnectAsync(CancellationToken ct)
    {
        await _instruments.InitializeAsync(ct).ConfigureAwait(false);
        foreach (Instrument instrument in _instruments.GetAll())
        {
            HandleInstrument(instrument);
        }

        _ws = CreateSocket(lane: 0);
        await _ws.ConnectAsync(ct).ConfigureAwait(false);

        int[] lanes;
        lock (_gate)
        {
            lanes = _candleLanes.Values.Select(l => l.Lane).Where(l => l > 0).Distinct().ToArray();
        }

        try
        {
            foreach (int lane in lanes)
            {
                await OpenCandleSocketAsync(lane, parameters: null, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            // Half connected is not connected: nothing is left open behind a connect that failed.
            await CloseSocketsAsync().ConfigureAwait(false);
            throw;
        }

        _closer = new CancellationTokenSource();
        _ = CloseCandlesLoopAsync(_closer.Token);
        NotifyConnected();
    }

    /// <summary>A connection that carries the subscriptions of one lane and asks for them again whenever it opens.</summary>
    private WebSocketClient CreateSocket(int lane)
    {
        WebSocketClient socket = new(new WebSocketClientConfig
        {
            Url = new Uri(KrakenVenue.WsBase(_config) + KrakenVenue.WsVersion),
            PingMessage = KrakenStream.PingMessage,
        }, Log)
        {
            OnText = HandleMessageAsync,
        };

        socket.OnConnected = isReconnect =>
        {
            // Nothing survives a reconnection here: the venue holds no subscriptions for a connection it
            // has lost, so a client that did not ask again would sit on an open socket receiving nothing.
            List<object> again;
            lock (_gate)
            {
                _opened.Add(socket);
                again = _subscriptions.Where(s => LaneOf(s.Key) == lane).Select(s => s.Value).ToList();
            }

            foreach (object parameters in again)
            {
                socket.SendText(KrakenStream.Subscribe(parameters));
            }

            if (isReconnect && lane == 0)
            {
                NotifyConnected();
            }

            return Task.CompletedTask;
        };
        socket.OnDisconnected = reason =>
        {
            lock (_gate)
            {
                if (lane == 0) { _books.Clear(); }

                // A candle whose connection is gone must not be closed by the clock as though it were complete.
                foreach (CandleSeries series in _forming.Keys
                    .Where(c => LaneOf(Key(KrakenStream.OhlcChannel, c.MarketKey, KrakenVenue.Interval(c.Spec))) == lane)
                    .ToList())
                {
                    _forming.Remove(series);
                }
            }

            if (lane == 0) { NotifyDisconnected(reason); }
            return Task.CompletedTask;
        };

        return socket;
    }

    public override async Task DisconnectAsync(CancellationToken ct)
    {
        _closer?.Cancel();
        lock (_gate) { _forming.Clear(); }
        _closer = null;
        await CloseSocketsAsync().ConfigureAwait(false);
        NotifyDisconnected("disconnect requested");
    }

    protected override void OnDispose()
    {
        _closer?.Cancel();
        CloseSocketsAsync().GetAwaiter().GetResult();
        _http.Dispose();
    }

    private async Task CloseSocketsAsync()
    {
        List<WebSocketClient> sockets;
        lock (_gate)
        {
            sockets = _candleSockets.Values.ToList();
            if (_ws is not null) { sockets.Insert(0, _ws); }
            _ws = null;
            _candleSockets.Clear();
            _opened.Clear();
        }

        foreach (WebSocketClient socket in sockets)
        {
            await socket.DisposeAsync().ConfigureAwait(false);
        }
    }

    public override async Task SubscribeAsync(SubscribeCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        switch (command)
        {
            case SubscribeInstruments:
                foreach (Instrument instrument in _instruments.GetAll())
                {
                    HandleInstrument(instrument);
                }

                return;

            case SubscribeInstrument si:
                if (_instruments.Find(si.MarketKey) is null)
                {
                    await _instruments.LoadAsync(si.MarketKey, ct).ConfigureAwait(false);
                }

                if (_instruments.Find(si.MarketKey) is { } loaded)
                {
                    HandleInstrument(loaded);
                }

                return;

            case SubscribeQuoteTicks q:
                Add(Key(KrakenStream.TickerChannel, q.MarketKey), new
                {
                    channel = KrakenStream.TickerChannel,
                    event_trigger = "bbo",
                    symbol = new[] { Raw(q.MarketKey) },
                });
                break;

            case SubscribeTradeTicks t:
                Add(Key(KrakenStream.TradeChannel, t.MarketKey), new
                {
                    channel = KrakenStream.TradeChannel,
                    symbol = new[] { Raw(t.MarketKey) },
                });
                break;

            case SubscribeOrderBookDeltas d:
                Add(Key(KrakenStream.BookChannel, d.MarketKey), new
                {
                    channel = KrakenStream.BookChannel,
                    symbol = new[] { Raw(d.MarketKey) },
                    depth = KrakenStream.BookDepth,
                });
                break;

            case SubscribeBars b when b.CandleSeries.Spec.PriceType != PriceType.Last:
                Sink.OnSubscriptionFailed(ClientId, command, "Kraken trade candles require a last-price series.");
                break;
            case SubscribeBars b when b.CandleSeries.IsProvider:
                {
                    int interval = KrakenVenue.Interval(b.CandleSeries.Spec);
                    lock (_gate)
                    {
                        _candleBars[CandleKey(Raw(b.CandleSeries.MarketKey), interval)] = b.CandleSeries;
                    }

                    await SubscribeCandlesAsync(Key(KrakenStream.OhlcChannel, b.CandleSeries.MarketKey, interval), b.CandleSeries.MarketKey, new
                    {
                        channel = KrakenStream.OhlcChannel,
                        symbol = new[] { Raw(b.CandleSeries.MarketKey) },
                        interval,
                    }, ct).ConfigureAwait(false);

                    break;
                }

            default:
                Sink.OnSubscriptionFailed(ClientId, command, $"{command.GetType().Name} is not supported by the Kraken spot data client");
                break;
        }
    }

    private readonly Dictionary<string, CandleSeries> _candleBars = new(StringComparer.Ordinal);

    public override Task UnsubscribeAsync(UnsubscribeCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        string? key = command switch
        {
            UnsubscribeQuoteTicks q => Key(KrakenStream.TickerChannel, q.MarketKey),
            UnsubscribeTradeTicks t => Key(KrakenStream.TradeChannel, t.MarketKey),
            UnsubscribeOrderBookDeltas d => Key(KrakenStream.BookChannel, d.MarketKey),
            UnsubscribeBars b => Key(KrakenStream.OhlcChannel, b.CandleSeries.MarketKey, KrakenVenue.Interval(b.CandleSeries.Spec)),
            _ => null,
        };

        if (key is null)
        {
            return Task.CompletedTask;
        }

        object? parameters;
        WebSocketClient? socket;
        lock (_gate)
        {
            if (!_subscriptions.Remove(key, out parameters))
            {
                return Task.CompletedTask;
            }

            int lane = LaneOf(key);
            socket = lane == 0 ? _ws : _candleSockets.GetValueOrDefault(lane);
            _candleLanes.Remove(key);

            if (command is UnsubscribeBars ub)
            {
                _candleBars.Remove(CandleKey(Raw(ub.CandleSeries.MarketKey), KrakenVenue.Interval(ub.CandleSeries.Spec)));
                _forming.Remove(ub.CandleSeries);
            }

            if (command is UnsubscribeOrderBookDeltas ud)
            {
                _books.Remove(ud.MarketKey);
            }
        }

        socket?.SendText(KrakenStream.Subscribe(parameters, subscribe: false));
        return Task.CompletedTask;
    }

    private static string Key(string channel, MarketKey id, int interval = 0) =>
        string.Create(CultureInfo.InvariantCulture, $"{channel}:{id}:{interval}");

    private static string CandleKey(string rawSymbol, int interval) =>
        string.Create(CultureInfo.InvariantCulture, $"{rawSymbol}:{interval}");

    private void Add(string key, object parameters)
    {
        bool added;
        lock (_gate)
        {
            added = _subscriptions.TryAdd(key, parameters);
        }

        if (added)
        {
            _ws?.SendText(KrakenStream.Subscribe(parameters));
        }
    }

    private int LaneOf(string key) => _candleLanes.TryGetValue(key, out var candles) ? candles.Lane : 0;

    private async Task SubscribeCandlesAsync(string key, MarketKey market, object parameters, CancellationToken ct)
    {
        int lane = 0;
        lock (_gate)
        {
            if (!_subscriptions.TryAdd(key, parameters)) { return; }
            HashSet<int> taken = _candleLanes.Values.Where(l => l.Market == market).Select(l => l.Lane).ToHashSet();
            while (taken.Contains(lane)) { lane++; }
            _candleLanes[key] = (market, lane);
        }

        if (lane == 0)
        {
            _ws?.SendText(KrakenStream.Subscribe(parameters));
            return;
        }

        WebSocketClient? main = _ws;
        try
        {
            await OpenCandleSocketAsync(lane, parameters, ct).ConfigureAwait(false);
        }
        catch when (!ReferenceEquals(main, _ws))
        {
            // Disconnected while the connection was opening. The subscription is kept for ConnectAsync.
        }
        catch
        {
            lock (_gate) { _subscriptions.Remove(key); _candleLanes.Remove(key); }
            throw;
        }
    }

    private async Task OpenCandleSocketAsync(int lane, object? parameters, CancellationToken ct)
    {
        WebSocketClient? socket;
        bool opened;
        lock (_gate)
        {
            // Before the client is connected there is nothing to open: ConnectAsync does it.
            if (_ws is null) { return; }
            if (!_candleSockets.TryGetValue(lane, out socket))
            {
                socket = _candleSockets[lane] = CreateSocket(lane);
            }

            opened = _opened.Contains(socket);
        }

        // A connection that has not opened yet asks for all it carries as it does. One that has opened reconnects
        // by itself and asks again when it does; calling ConnectAsync on it would cancel that.
        if (!opened)
        {
            await socket.ConnectAsync(ct).ConfigureAwait(false);
        }
        else if (parameters is not null && socket.IsConnected)
        {
            socket.SendText(KrakenStream.Subscribe(parameters));
        }
    }

    private static string Raw(MarketKey id) => KrakenVenue.ToRawSymbol(id);

    private Instrument? InstrumentFor(string rawSymbol)
    {
        MarketKey id = KrakenVenue.ToMarketKey(rawSymbol);
        return _instruments.Find(id) ?? Services.Cache.Instrument(id);
    }

    private Task HandleMessageAsync(string text)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;

            // A request's answer names the method it answers, except that a refused subscription answers with the
            // method "subscribe" whatever was asked - an amend, a cancel and an order all come back that way. So a
            // failure is recognised by its success flag rather than by the method it claims.
            if (root.Has("method"))
            {
                if (root.TryGetProperty("success", out JsonElement success) && success.ValueKind == JsonValueKind.False)
                {
                    Log.LogWarning("Kraken spot refused a stream request: {Error}", root.Str("error"));
                }

                return Task.CompletedTask;
            }

            string channel = root.Str("channel");
            if (!root.TryGetProperty("data", out JsonElement data))
            {
                // status and heartbeat, which carry no instrument data.
                return Task.CompletedTask;
            }

            bool snapshot = root.Str("type") == "snapshot";
            switch (channel)
            {
                case KrakenStream.TickerChannel:
                    foreach (JsonElement row in data.EnumerateArray())
                    {
                        HandleTicker(row);
                    }

                    break;

                case KrakenStream.TradeChannel:
                    foreach (JsonElement row in data.EnumerateArray())
                    {
                        HandleTrade(row);
                    }

                    break;

                case KrakenStream.BookChannel:
                    foreach (JsonElement row in data.EnumerateArray())
                    {
                        HandleBook(row, snapshot);
                    }

                    break;

                case KrakenStream.OhlcChannel:
                    foreach (JsonElement row in data.EnumerateArray())
                    {
                        HandleCandle(row, snapshot);
                    }

                    break;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            Log.LogWarning(e, "Kraken spot: unreadable stream message");
        }

        return Task.CompletedTask;
    }

    private void HandleTicker(JsonElement d)
    {
        if (InstrumentFor(d.Str("symbol")) is not { } instrument)
        {
            return;
        }

        if (d.Dec("bid") <= 0m || d.Dec("ask") <= 0m || d.Dec("bid_qty") <= 0m || d.Dec("ask_qty") <= 0m) { return; }
        HandleData(new QuoteTick(
            instrument.Id,
            instrument.MakePrice(d.Dec("bid")),
            instrument.MakePrice(d.Dec("ask")),
            instrument.MakeQuantity(d.Dec("bid_qty")),
            instrument.MakeQuantity(d.Dec("ask_qty")),
            d.Iso("timestamp"),
            Clock.Timestamp));
    }

    private void HandleTrade(JsonElement d)
    {
        if (InstrumentFor(d.Str("symbol")) is not { } instrument)
        {
            return;
        }

        if (d.Dec("price") <= 0m || d.Dec("qty") <= 0m) { return; }
        HandleData(new TradeTick(
            instrument.Id,
            instrument.MakePrice(d.Dec("price")),
            instrument.MakeQuantity(d.Dec("qty")),
            d.Str("side") == "buy" ? AggressorSide.Buyer : AggressorSide.Seller,
            new TradeId(d.Str("trade_id")),
            d.Iso("timestamp"),
            Clock.Timestamp));
    }

    /// <summary>
    /// The book, kept so that the top of it is the top of it. The venue sends a snapshot and then deltas in which a
    /// price with a zero quantity is a level that has gone; a quote published straight from a delta would name
    /// whichever level moved as the best one.
    /// </summary>
    private void HandleBook(JsonElement d, bool snapshot)
    {
        if (InstrumentFor(d.Str("symbol")) is not { } instrument)
        {
            return;
        }

        UnixNanos time = d.Iso("timestamp");
        UnixNanos received = Clock.Timestamp;
        List<OrderBookDelta> changes = [];
        QuoteTick? quote = null;
        ulong sequence;
        lock (_gate)
        {
            if (!_books.TryGetValue(instrument.Id, out Book? book))
            {
                if (!snapshot) { return; }
                book = new Book();
                _books[instrument.Id] = book;
            }

            bool subscribed = _subscriptions.ContainsKey(Key(KrakenStream.BookChannel, instrument.Id));
            sequence = ++_bookSequence;
            if (snapshot)
            {
                book.Bids.Clear();
                book.Asks.Clear();
                if (subscribed) { changes.Add(OrderBookDelta.Clear(instrument.Id, sequence, time, received)); }
            }

            void Side(SortedDictionary<decimal, decimal> side, string name, OrderSide direction)
            {
                // Compare the retained depth. The venue can displace an old level without an explicit deletion.
                var previous = subscribed && !snapshot ? new Dictionary<decimal, decimal>(side) : null;
                Apply(side, d, name);
                if (!subscribed) { return; }
                void Record(BookAction action, decimal price, decimal size)
                {
                    BookOrder level = new(direction, instrument.MakePrice(price), instrument.MakeQuantity(size), (ulong)changes.Count + 1);
                    changes.Add(new OrderBookDelta(instrument.Id, action, level, RecordFlags.None, sequence, time, received));
                }

                if (previous is not null)
                {
                    foreach (decimal price in previous.Keys)
                    {
                        if (!side.ContainsKey(price)) { Record(BookAction.Delete, price, 0m); }
                    }
                }

                foreach (var (price, size) in side)
                {
                    if (previous is null || !previous.TryGetValue(price, out decimal old) || old != size)
                    {
                        Record(snapshot ? BookAction.Add : BookAction.Update, price, size);
                    }
                }
            }

            Side(book.Bids, "bids", OrderSide.Buy);
            Side(book.Asks, "asks", OrderSide.Sell);
            if (book.Bids.Count > 0 && book.Asks.Count > 0)
            {
                var (bid, bidSize) = book.Bids.First();
                var (ask, askSize) = book.Asks.First();
                quote = new QuoteTick(instrument.Id, instrument.MakePrice(bid), instrument.MakePrice(ask),
                    instrument.MakeQuantity(bidSize), instrument.MakeQuantity(askSize), time, received);
            }
        }

        if (quote is { } top) { HandleData(top); }
        if (changes.Count > 0)
        {
            RecordFlags flags = snapshot ? RecordFlags.Snapshot | RecordFlags.Last : RecordFlags.Last;
            HandleData(new OrderBookDeltas(instrument.Id, changes, flags, sequence, time, received));
        }
    }

    private static void Apply(SortedDictionary<decimal, decimal> side, JsonElement d, string name)
    {
        if (!d.TryGetProperty(name, out JsonElement levels) || levels.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement level in levels.EnumerateArray())
        {
            decimal price = level.Dec("price");
            decimal qty = level.Dec("qty");
            if (price <= 0m || qty < 0m) { continue; }
            if (qty == 0m)
            {
                side.Remove(price);
                continue;
            }

            side[price] = qty;
        }

        // Levels displaced outside the requested depth receive no explicit delete.
        while (side.Count > KrakenStream.BookDepth) { side.Remove(side.Last().Key); }
    }

    /// <summary>
    /// A candle row. The venue carries the interval's END in <c>timestamp</c> and its start in
    /// <c>interval_begin</c>, so a bar is stamped with what the venue says rather than with a computed sum - and
    /// the two together are what says when one candle has given way to the next.
    /// <para>
    /// The row is the candle as it stands, resent as trades arrive, and the venue never says a candle is closed. So
    /// a candle is published when a row for a later interval arrives, or when its interval has passed by the grace
    /// below - which is what covers an interval with no trade in it, where the venue sends nothing at all.
    /// </para>
    /// </summary>
    private void HandleCandle(JsonElement d, bool snapshot)
    {
        CandleSeries candleSeries;
        lock (_gate)
        {
            if (!_candleBars.TryGetValue(CandleKey(d.Str("symbol"), (int)d.Long("interval")), out candleSeries))
            {
                return;
            }
        }

        UnixNanos close = d.Iso("timestamp");
        if (close == default)
        {
            return;
        }

        Candle update = new(
            close.Value,
            d.Dec("open"),
            d.Dec("high"),
            d.Dec("low"),
            d.Dec("close"),
            d.Dec("volume"));

        if (!KrakenHistory.ValidRange(update.Open, update.High, update.Low, update.Close) || update.Volume < 0m) { return; }
        Candle? closed = null;
        lock (_gate)
        {
            if (_forming.TryGetValue(candleSeries, out Candle? current))
            {
                if (update.CloseNanos < current.CloseNanos)
                {
                    return;
                }

                if (update.CloseNanos > current.CloseNanos)
                {
                    closed = current;
                }
            }

            _forming[candleSeries] = update;
        }

        // The snapshot includes history. Keep only the newest forming interval in
        // each series and let the next live update or the clock close it.
        if (snapshot) { return; }

        if (closed is not null)
        {
            Publish(candleSeries, closed, revision: false);
        }

        if (_config.HandleRevisedBars)
        {
            Publish(candleSeries, update, revision: true);
        }
    }

    private void Publish(CandleSeries candleSeries, Candle candle, bool revision)
    {
        if ((_instruments.Find(candleSeries.MarketKey) ?? Services.Cache.Instrument(candleSeries.MarketKey)) is not { } instrument)
        {
            return;
        }

        UnixNanos close = new(candle.CloseNanos);
        Bar bar = new(
            candleSeries,
            instrument.MakePrice(candle.Open),
            instrument.MakePrice(candle.High),
            instrument.MakePrice(candle.Low),
            instrument.MakePrice(candle.Close),
            instrument.MakeQuantity(candle.Volume),
            close,
            Clock.Timestamp);

        HandleData(revision ? bar with { IsRevision = true } : bar);
    }

    /// <summary>
    /// Closes a candle whose interval has passed. Without this a quiet interval would leave the previous candle
    /// unpublished until the next trade, which on an illiquid pair can be hours - and the bar that eventually
    /// arrived would be the right bar at the wrong time.
    /// </summary>
    private async Task CloseCandlesLoopAsync(CancellationToken ct)
    {
        using PeriodicTimer timer = new(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                long now = Clock.Timestamp.Value;
                long grace = _closeGrace.Ticks * UnixNanos.NanosPerTick;
                List<(CandleSeries CandleSeries, Candle Candle)> due = new();
                lock (_gate)
                {
                    foreach ((CandleSeries candleSeries, Candle candle) in _forming.ToList())
                    {
                        if (now < candle.CloseNanos + grace)
                        {
                            continue;
                        }

                        due.Add((candleSeries, candle));

                        // The next interval starts flat at this one's close, so a run of quiet intervals produces a
                        // continuous series rather than a gap.
                        _forming[candleSeries] = new Candle(
                            candle.CloseNanos + candleSeries.Spec.IntervalNanos,
                            candle.Close,
                            candle.Close,
                            candle.Close,
                            candle.Close,
                            0m);
                    }
                }

                foreach ((CandleSeries candleSeries, Candle candle) in due)
                {
                    Publish(candleSeries, candle, revision: false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Disconnecting.
        }
    }

    public override async Task RequestAsync(RequestCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        try
        {
            switch (command)
            {
                case RequestBars rb:
                    SendResponse(rb, typeof(Bar), await BarsAsync(rb, ct).ConfigureAwait(false));
                    break;
                case RequestTradeTicks rt:
                    SendResponse(rt, typeof(TradeTick), await TradesAsync(rt, ct).ConfigureAwait(false));
                    break;
                case RequestInstrument ri:
                    await _instruments.LoadAsync(ri.MarketKey, ct).ConfigureAwait(false);
                    if (_instruments.Find(ri.MarketKey) is { } instrument)
                    {
                        HandleInstrument(instrument);
                    }

                    SendResponse(ri, typeof(Instrument), []);
                    break;
                default:
                    SendErrorResponse(command, $"{command.GetType().Name} is not supported by the Kraken spot data client");
                    break;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.LogError(e, "Kraken spot request {Request} failed", command.GetType().Name);
            SendErrorResponse(command, e.Message);
        }
    }

    // History goes through KrakenHistory, which a catalog download calls as well, so stored and live bars agree.
    private async Task<IReadOnlyList<IData>> BarsAsync(RequestBars request, CancellationToken ct)
    {
        Instrument instrument = RequireLoaded((_instruments.Find(request.CandleSeries.MarketKey) ?? Services.Cache.Instrument(request.CandleSeries.MarketKey)), request.CandleSeries.MarketKey);

        IReadOnlyList<Bar> bars = await KrakenHistory
            .FetchBarsAsync(_http, instrument, request.CandleSeries, request.Start, request.End, request.Limit, Clock.Timestamp, ct)
            .ConfigureAwait(false);

        return [.. bars.Cast<IData>()];
    }

    /// <summary>
    /// Recent trades. The row is a flat array - price, volume, time in FRACTIONAL SECONDS, the taker's side as a
    /// single letter, the order type, a misc field and the trade id - and the fractional seconds are the part worth
    /// noting: read as whole seconds every trade in a second would share a timestamp.
    /// </summary>
    private async Task<IReadOnlyList<IData>> TradesAsync(RequestTradeTicks request, CancellationToken ct)
    {
        Instrument instrument = RequireLoaded((_instruments.Find(request.MarketKey) ?? Services.Cache.Instrument(request.MarketKey)), request.MarketKey);

        Dictionary<string, string> query = new(StringComparer.Ordinal) { ["pair"] = Raw(request.MarketKey) };
        List<TradeTick> trades = [];
        HashSet<string> ids = new(StringComparer.Ordinal);
        const int pageSize = 1000;
        int requests = 0;
        int wanted = request.Limit ?? pageSize;
        if (request.Start is { } start && request.End is { } stop)
        {
            await ReadAsync(start.Value, stop.Value).ConfigureAwait(false);
            wanted = request.Limit ?? trades.Count;
        }
        else
        {
            // Without an end the venue's newest page is already the correct tail, even
            // when a lower bound is supplied. With since, Kraken serves the oldest page.
            long? upper = request.End?.Value;
            if (upper is null)
            {
                await ReadAsync(null, null).ConfigureAwait(false);
                if (trades.Count == pageSize && wanted > pageSize)
                {
                    upper = trades.Min(t => t.EventTime.Value);
                }
            }

            // Kraken has no backwards cursor. Search successively older windows and
            // finish each one in forward order before taking the newest requested rows.
            // Overlapping endpoints are safe because IDs are unique within the pair.
            long lower = request.Start?.Value ?? 0;
            long width = UnixNanos.NanosPerMinute;
            while (upper is { } right && right >= lower && trades.Count < wanted)
            {
                long left = Math.Max(lower, right - width);
                await ReadAsync(left, right).ConfigureAwait(false);
                if (left == lower)
                {
                    break;
                }

                upper = left;
                width = Math.Min(width, long.MaxValue / 4) * 4;
            }
        }

        return [.. trades.OrderBy(t => t.EventTime.Value).TakeLast(wanted).Cast<IData>()];

        async Task ReadAsync(long? since, long? until)
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (++requests > 64 && (request.Start is null || request.End is null))
                {
                    throw new InvalidDataException("Kraken trade lookup exceeded its page budget. Specify a narrower window.");
                }

                if (since is { } cursor)
                {
                    query["since"] = cursor.ToString(CultureInfo.InvariantCulture);
                }

                JsonElement result = await _http.GetPublicAsync(
                    KrakenVenue.RestVersion + "/public/Trades", query, ct).ConfigureAwait(false);
                int rowCount = 0;
                bool pastWindow = false;
                foreach (JsonProperty property in result.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    rowCount += property.Value.GetArrayLength();
                    foreach (JsonElement row in property.Value.EnumerateArray())
                    {
                        if (row.ValueKind != JsonValueKind.Array || row.GetArrayLength() < 7)
                        {
                            continue;
                        }

                        UnixNanos ts = new((long)(row[2].DecValue() * UnixNanos.NanosPerSecond));
                        if (until is { } end && ts.Value > end)
                        {
                            pastWindow = true;
                            continue;
                        }

                        if (request.Start is { } from && ts < from)
                        {
                            continue;
                        }

                        string tradeId = row[6].ToString();
                        if (!ids.Add(tradeId))
                        {
                            continue;
                        }

                        trades.Add(new TradeTick(
                            instrument.Id,
                            instrument.MakePrice(row[0].DecValue()),
                            instrument.MakeQuantity(row[1].DecValue()),
                            row[3].GetString() == "b" ? AggressorSide.Buyer : AggressorSide.Seller,
                            new TradeId(tradeId),
                            ts,
                            Clock.Timestamp));
                    }
                }

                if (since is null || pastWindow || rowCount < pageSize)
                {
                    return;
                }

                // Keep the entire venue cursor. Going through a floating-point timestamp loses nanoseconds.
                if (!long.TryParse(result.Str("last"), NumberStyles.None, CultureInfo.InvariantCulture, out long next) || next <= since)
                {
                    throw new InvalidDataException("Kraken trade history did not advance its cursor.");
                }

                if (next > until)
                {
                    return;
                }

                since = next;
            }
        }
    }
}
