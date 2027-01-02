using System.Globalization;
using System.IO.Compression;
using System.Text;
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

namespace Bytex.Adapters.Hyperliquid;

/// <summary>
/// Market data from this venue's perpetuals: best bid and ask, matched trades, candles, a twenty-level book, and the
/// mark price and funding rate a perpetual is priced against. Bars come over the same <c>/info</c> read a catalog
/// download uses.
/// <para>
/// The socket is one address for everything - no per-topic path, no connection token, no address handed out per
/// connection - and a subscription is a JSON message naming a type and a coin. A subscription is ACKNOWLEDGED, on a
/// channel of its own, which is worth knowing because a subscription to a coin the venue does not list is refused
/// there rather than by silence.
/// </para>
/// <para>
/// The book is the one channel that has to be kept here. It arrives complete once, twenty levels a side, and then as
/// changes about twice a second. The venue still has a channel that sends the whole book each time, <c>l2Book</c>,
/// but it now sends it only every several seconds. What is published is the complete book after each change. The
/// asset context - mark, oracle, funding - arrives complete every few seconds.
/// </para>
/// </summary>
public sealed class HyperliquidDataClient : DataClientBase
{
    private readonly HyperliquidDataClientConfig _config;
    private readonly HyperliquidHttp _http;
    private readonly HyperliquidInstrumentProvider _instruments;
    private readonly HashSet<string> _subscriptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CandleSeries> _candleSubscriptions = new(StringComparer.Ordinal);
    // A reconnect may refresh the current candle, but it must never reopen a closed one.
    private readonly Dictionary<CandleSeries, long> _minimumOpenMs = new();
    private readonly Dictionary<MarketKey, (UnixNanos Time, HashSet<string> Ids)> _lastTrades = new();
    private readonly HashSet<(string Coin, Type Kind)> _interests = new();

    /// <summary>The newest state of each forming candle, so the one before it can be published when it closes.</summary>
    private readonly Dictionary<CandleSeries, Bar> _lastForming = new();
    private readonly object _gate = new();
    private WebSocketClient? _ws;
    private CancellationTokenSource? _closer;
    private Task? _closing;
    private ulong _bookSequence;

    /// <summary>The venue's twenty levels a side by coin, exactly as it counts them: a change names levels by position.</summary>
    private readonly Dictionary<string, BookLevels> _books = new(StringComparer.Ordinal);

    public HyperliquidDataClient(ClientId clientId, HyperliquidDataClientConfig config, TradingRuntimeServices services)
        : base(clientId, HyperliquidVenue.Venue, services)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _http = new HyperliquidHttp(config, Log);
        _instruments = new HyperliquidInstrumentProvider(_http, config.InstrumentProvider, Log);
    }

    public HyperliquidInstrumentProvider Instruments => _instruments;

    public override async Task ConnectAsync(CancellationToken ct)
    {
        await _instruments.InitializeAsync(ct).ConfigureAwait(false);
        foreach (Instrument instrument in _instruments.GetAll())
        {
            HandleInstrument(instrument);
        }

        _ws = new WebSocketClient(new WebSocketClientConfig
        {
            Url = new Uri(HyperliquidVenue.WsBase(_config) + HyperliquidVenue.WsPath),

            // The keepalive is a JSON message rather than a websocket ping frame, so it goes through PingMessage and
            // not through the protocol.
            PingMessage = HyperliquidVenue.PingMessage,
            PingInterval = HyperliquidVenue.PingInterval,
        }, Log)
        {
            OnText = HandleMessageAsync,
            OnConnected = isReconnect =>
            {
                // A reconnected socket has no subscriptions at all: the venue keeps none across a connection.
                List<string> again;
                lock (_gate)
                {
                    again = _subscriptions.ToList();
                }

                foreach (string subscription in again)
                {
                    _ws?.SendText(subscription);
                }

                if (isReconnect)
                {
                    NotifyConnected();
                }

                return Task.CompletedTask;
            },
            OnDisconnected = reason =>
            {
                InvalidateFormingCandles();
                lock (_gate) { _books.Clear(); }
                NotifyDisconnected(reason);
                return Task.CompletedTask;
            },
        };

        await _ws.ConnectAsync(ct).ConfigureAwait(false);
        _closer = new CancellationTokenSource();
        _closing = CloseCandlesAsync(_closer.Token);
        NotifyConnected();
    }

    public override async Task DisconnectAsync(CancellationToken ct)
    {
        StopClosing();
        if (_closing is { } closing) { await closing.ConfigureAwait(false); }
        _closing = null;
        if (_ws is not null)
        {
            await _ws.DisposeAsync().ConfigureAwait(false);
            _ws = null;
        }

        InvalidateFormingCandles();
        NotifyDisconnected("disconnect requested");
    }

    private void InvalidateFormingCandles()
    {
        // A missing trade during an outage can change every field of a forming candle.
        // Neither the clock nor a successor can confirm its pre-disconnect snapshot.
        lock (_gate)
        {
            _lastForming.Clear();
        }
    }

    private void StopClosing()
    {
        if (Interlocked.Exchange(ref _closer, null) is { } closer)
        {
            closer.Cancel();
            closer.Dispose();
        }
    }

    protected override void OnDispose()
    {
        StopClosing();
        _ws?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _http.Dispose();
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

            // The best bid and ask on their own. The book channel carries the same two at the top of twenty levels,
            // so subscribing to both would publish every quote twice.
            case SubscribeQuoteTicks q:
                Subscribe(HyperliquidChannels.Bbo, HyperliquidVenue.ToCoin(q.MarketKey));
                break;

            case SubscribeTradeTicks t:
                Subscribe(HyperliquidChannels.Trades, HyperliquidVenue.ToCoin(t.MarketKey));
                break;

            case SubscribeOrderBookDeltas d:
                Subscribe(HyperliquidChannels.L2, HyperliquidVenue.ToCoin(d.MarketKey));
                break;

            case SubscribeBars b when b.CandleSeries.IsProvider && b.CandleSeries.Spec.PriceType == PriceType.Last
                && HyperliquidVenue.IntervalOrNull(b.CandleSeries.Spec) is { } interval:
                {
                    string message = HyperliquidChannels.Subscribe(
                        HyperliquidChannels.Candle,
                        HyperliquidVenue.ToCoin(b.CandleSeries.MarketKey),
                        interval);

                    lock (_gate)
                    {
                        _candleSubscriptions[CandleKey(b.CandleSeries)] = b.CandleSeries;
                    }

                    Send(message);
                    break;
                }

            // Mark price, oracle price and funding arrive in one asset context.
            case SubscribeIndexPrices i:
                SubscribeContext(i.MarketKey, command.GetType());
                break;
            case SubscribeMarkPrices m:
                SubscribeContext(m.MarketKey, command.GetType());
                break;

            case SubscribeFundingRates f:
                SubscribeContext(f.MarketKey, command.GetType());
                break;

            default:
                Sink.OnSubscriptionFailed(ClientId, command, $"{command.GetType().Name} is not supported by the Hyperliquid data client");
                break;
        }
    }

    public override Task UnsubscribeAsync(UnsubscribeCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        (string Channel, string Coin, string? Interval)? topic = command switch
        {
            UnsubscribeQuoteTicks q => (HyperliquidChannels.Bbo, HyperliquidVenue.ToCoin(q.MarketKey), null),
            UnsubscribeTradeTicks t => (HyperliquidChannels.Trades, HyperliquidVenue.ToCoin(t.MarketKey), null),
            UnsubscribeOrderBookDeltas d => (HyperliquidChannels.L2, HyperliquidVenue.ToCoin(d.MarketKey), null),
            UnsubscribeIndexPrices i => (HyperliquidChannels.ActiveAssetCtx, HyperliquidVenue.ToCoin(i.MarketKey), null),
            UnsubscribeMarkPrices m => (HyperliquidChannels.ActiveAssetCtx, HyperliquidVenue.ToCoin(m.MarketKey), null),
            UnsubscribeFundingRates f => (HyperliquidChannels.ActiveAssetCtx, HyperliquidVenue.ToCoin(f.MarketKey), null),
            UnsubscribeBars b when b.CandleSeries.IsProvider && b.CandleSeries.Spec.PriceType == PriceType.Last
                && HyperliquidVenue.IntervalOrNull(b.CandleSeries.Spec) is { } interval =>
                (HyperliquidChannels.Candle, HyperliquidVenue.ToCoin(b.CandleSeries.MarketKey), interval),
            _ => null,
        };

        if (topic is not { } t2)
        {
            return Task.CompletedTask;
        }

        string subscribed = HyperliquidChannels.Subscribe(t2.Channel, t2.Coin, t2.Interval);
        bool removed;
        lock (_gate)
        {
            if (command is UnsubscribeMarkPrices or UnsubscribeFundingRates or UnsubscribeIndexPrices)
            {
                Type kind = command switch
                {
                    UnsubscribeIndexPrices => typeof(SubscribeIndexPrices),
                    UnsubscribeFundingRates => typeof(SubscribeFundingRates),
                    _ => typeof(SubscribeMarkPrices),
                };
                if (!_interests.Remove((t2.Coin, kind)) || _interests.Any(t => t.Coin == t2.Coin))
                {
                    return Task.CompletedTask;
                }
            }

            removed = _subscriptions.Remove(subscribed);
            if (command is UnsubscribeOrderBookDeltas) { _books.Remove(t2.Coin); }
            if (command is UnsubscribeTradeTicks trades) { _lastTrades.Remove(trades.MarketKey); }
            if (command is UnsubscribeBars ub && _candleSubscriptions.Remove(CandleKey(ub.CandleSeries), out CandleSeries candleSeries))
            {
                _minimumOpenMs.Remove(candleSeries);
                _lastForming.Remove(candleSeries);
                removed = true;
            }
        }

        if (removed)
        {
            _ws?.SendText(HyperliquidChannels.Subscribe(t2.Channel, t2.Coin, t2.Interval, subscribe: false));
        }

        return Task.CompletedTask;
    }

    /// <summary>A channel and coin, remembered so a reconnected socket can be told about it again.</summary>
    private void SubscribeContext(MarketKey key, Type kind)
    {
        string coin = HyperliquidVenue.ToCoin(key);
        lock (_gate)
        {
            _interests.Add((coin, kind));
            Subscribe(HyperliquidChannels.ActiveAssetCtx, coin);
        }
    }

    private void Subscribe(string channel, string coin) => Send(HyperliquidChannels.Subscribe(channel, coin, null));

    private void Send(string message)
    {
        bool added;
        lock (_gate)
        {
            added = _subscriptions.Add(message);
        }

        if (added)
        {
            _ws?.SendText(message);
        }
    }

    /// <summary>
    /// How a candle message is matched back to the bar type that asked for it. The message carries the coin and the
    /// interval and nothing of the subscription, so the pair is the key.
    /// </summary>
    private static string CandleKey(CandleSeries candleSeries) =>
        HyperliquidVenue.ToCoin(candleSeries.MarketKey) + "|" + HyperliquidVenue.Interval(candleSeries.Spec);

    private static string CandleKey(string coin, string interval) => coin + "|" + interval;

    private Instrument? InstrumentFor(string coin)
    {
        MarketKey id = HyperliquidVenue.ToMarketKey(coin);
        return _instruments.Find(id) ?? Services.Cache.Instrument(id);
    }

    private Task HandleMessageAsync(string text)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            string channel = root.Str(HyperliquidChannels.ChannelField);
            if (!root.TryGetProperty(HyperliquidChannels.DataField, out JsonElement data))
            {
                return Task.CompletedTask;
            }

            switch (channel)
            {
                case HyperliquidChannels.Bbo:
                    HandleBbo(data);
                    break;
                case HyperliquidChannels.Trades:
                    HandleTrades(data);
                    break;
                case HyperliquidChannels.L2:
                    HandleBook(data);
                    break;
                case HyperliquidChannels.Candle:
                    HandleCandle(data);
                    break;
                case HyperliquidChannels.ActiveAssetCtx:
                    HandleAssetContext(data);
                    break;

                // The venue echoes back every subscription it accepted. Not noise: a subscription to something the
                // venue does not list is refused on the error channel instead, so seeing the echo is the only
                // confirmation there is that a stream will ever arrive.
                case HyperliquidChannels.SubscriptionResponse:
                    Log.LogDebug("Hyperliquid accepted a subscription: {Data}", data.GetRawText());
                    break;
                case HyperliquidChannels.Error:
                    Log.LogWarning("Hyperliquid stream error: {Data}", data.GetRawText());
                    break;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            Log.LogWarning(e, "Hyperliquid: unreadable stream message");
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// The best bid and ask, as a two-element array rather than two named fields: index 0 is the bid and index 1 the
    /// ask, each an object with a price, a size and a count of orders behind it.
    /// </summary>
    private void HandleBbo(JsonElement d)
    {
        Instrument? instrument = InstrumentFor(d.Str(HyperliquidChannels.Coin));
        if (instrument is null || !d.TryGetProperty(HyperliquidChannels.Bbo, out JsonElement bbo)
            || bbo.ValueKind != JsonValueKind.Array || bbo.GetArrayLength() < 2)
        {
            return;
        }

        // Either side can be null when nothing is resting there, which is a real state on a thin asset and not an
        // error - a quote with half of it missing is not a quote.
        if (bbo[0].ValueKind != JsonValueKind.Object || bbo[1].ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (!TryLevel(instrument, bbo[0], out var bid, out var bidSize)
            || !TryLevel(instrument, bbo[1], out var ask, out var askSize)) { return; }

        HandleData(new QuoteTick(
            instrument.Id, bid, ask, bidSize, askSize,
            d.Ms(HyperliquidChannels.Time),
            Clock.Timestamp));
    }

    private static bool TryLevel(Instrument instrument, JsonElement row, out Price price, out Quantity size) =>
        TryLevel(
            instrument,
            Number(row, HyperliquidChannels.Price) ?? 0m,
            Number(row, HyperliquidChannels.Size) ?? 0m,
            out price,
            out size);

    private static bool TryLevel(Instrument instrument, decimal px, decimal qty, out Price price, out Quantity size)
    {
        price = default;
        size = default;
        if (px <= 0m || qty <= 0m) { return false; }
        price = instrument.MakePrice(px);
        size = instrument.MakeQuantity(qty);
        return price.Value > 0m && size.Value > 0m;
    }

    private static decimal? Number(JsonElement row, string field) =>
        decimal.TryParse(row.Str(field), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value) ? value : null;

    /// <summary>
    /// Matched trades, several per message. The side is the AGGRESSOR's, spelled <c>B</c> and <c>A</c> for bid and
    /// ask - so <c>B</c> means the resting bid was not what was hit: the buyer crossed.
    /// </summary>
    private void HandleTrades(JsonElement d)
    {
        if (d.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement row in d.EnumerateArray().OrderBy(row => row.Long(HyperliquidChannels.Time)))
        {
            Instrument? instrument = InstrumentFor(row.Str(HyperliquidChannels.Coin));
            if (instrument is null)
            {
                continue;
            }

            if (!TryLevel(instrument, row, out var price, out var size)) { continue; }
            UnixNanos timestamp = row.Ms(HyperliquidChannels.Time);
            string id = row.Str(HyperliquidChannels.TradeId);
            lock (_gate)
            {
                if (!_lastTrades.TryGetValue(instrument.Id, out var latest) || timestamp > latest.Time)
                {
                    _lastTrades[instrument.Id] = latest = (timestamp, new(StringComparer.Ordinal));
                }

                if (timestamp < latest.Time || !latest.Ids.Add(id)) { continue; }
            }

            HandleData(new TradeTick(
                instrument.Id,
                price,
                size,
                row.Str(HyperliquidChannels.Side) == HyperliquidChannels.BuyAggressor ? AggressorSide.Buyer : AggressorSide.Seller,
                new TradeId(id),
                timestamp,
                Clock.Timestamp));
        }
    }

    /// <summary>
    /// The book, as one complete snapshot and then the changes to it. A change is sent as JSON or, when that is
    /// shorter, as compressed JSON, and only the decompressed text says which coin it is for.
    /// </summary>
    private void HandleBook(JsonElement d)
    {
        if (d.TryGetProperty(HyperliquidChannels.BookSnapshot, out JsonElement snapshot))
        {
            HandleBookSnapshot(snapshot);
        }
        else if (d.TryGetProperty(HyperliquidChannels.BookChange, out JsonElement change))
        {
            HandleBookChange(change);
        }
        else if (d.Str(HyperliquidChannels.BookCompressedChange) is { Length: > 0 } packed)
        {
            JsonDocument unpacked;
            try
            {
                using MemoryStream bytes = new(Convert.FromBase64String(packed));
                using DeflateStream inflated = new(bytes, CompressionMode.Decompress);
                unpacked = JsonDocument.Parse(inflated);
            }
            catch (Exception e) when (e is FormatException or InvalidDataException or JsonException)
            {
                // Whose change was lost cannot be told, so every book kept here may now be wrong.
                Log.LogWarning(e, "Hyperliquid: unreadable book change, asking for every book again");
                List<string> coins;
                lock (_gate) { coins = _books.Keys.ToList(); }
                foreach (string coin in coins) { RestartBook(coin); }
                return;
            }

            using (unpacked) { HandleBookChange(unpacked.RootElement); }
        }
    }

    private void HandleBookSnapshot(JsonElement d)
    {
        string coin = d.Str(HyperliquidChannels.Coin);
        if (!d.TryGetProperty(HyperliquidChannels.Levels, out JsonElement levels)
            || levels.ValueKind != JsonValueKind.Array || levels.GetArrayLength() < 2
            || levels[0].ValueKind != JsonValueKind.Array || levels[1].ValueKind != JsonValueKind.Array)
        {
            return;
        }

        static List<BookLevel> Side(JsonElement rows) => rows.EnumerateArray()
            .Select(row => new BookLevel(
                Number(row, HyperliquidChannels.Price) ?? 0m,
                Number(row, HyperliquidChannels.Size) ?? 0m))
            .ToList();

        BookLevels book = new(Side(levels[0]), Side(levels[1]));
        lock (_gate) { _books[coin] = book; }
        PublishBook(coin, book, d.Ms(HyperliquidChannels.Time));
    }

    /// <summary>
    /// One change. The levels to drop are named by their position in the book BEFORE the change, so they go first;
    /// what is left is then added to or replaced by price.
    /// </summary>
    private void HandleBookChange(JsonElement d)
    {
        string coin = d.Str(HyperliquidChannels.ChangeCoin);
        BookLevels? book;
        lock (_gate) { _books.TryGetValue(coin, out book); }

        // Not subscribed any more, or asked for again and waiting for the snapshot.
        if (book is null) { return; }

        if (!TryApply(d, book))
        {
            Log.LogWarning("Hyperliquid: a book change for {Coin} does not fit the book, asking for it again", coin);
            RestartBook(coin);
            return;
        }

        PublishBook(coin, book, d.Ms(HyperliquidChannels.ChangeTime));
    }

    private static bool TryApply(JsonElement d, BookLevels book)
    {
        if (!d.TryGetProperty(HyperliquidChannels.ChangedLevels, out JsonElement changed)
            || !d.TryGetProperty(HyperliquidChannels.RemovedLevels, out JsonElement removed)
            || changed.ValueKind != JsonValueKind.Array || changed.GetArrayLength() < 2
            || removed.ValueKind != JsonValueKind.Array || removed.GetArrayLength() < 2)
        {
            return false;
        }

        return Side(book.Bids, 0, descending: true) && Side(book.Asks, 1, descending: false);

        bool Side(List<BookLevel> levels, int side, bool descending)
        {
            if (changed[side].ValueKind != JsonValueKind.Array || removed[side].ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            SortedSet<int> gone = new();
            foreach (JsonElement row in removed[side].EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Number || !row.TryGetInt32(out int index)
                    || index < 0 || index >= levels.Count)
                {
                    return false;
                }

                gone.Add(index);
            }

            foreach (int index in gone.Reverse()) { levels.RemoveAt(index); }

            foreach (JsonElement row in changed[side].EnumerateArray())
            {
                if (Number(row, HyperliquidChannels.ChangePrice) is not { } price
                    || Number(row, HyperliquidChannels.ChangeSize) is not { } size)
                {
                    return false;
                }

                int at = levels.FindIndex(l => descending ? l.Price <= price : l.Price >= price);
                BookLevel level = new(price, size);
                if (at < 0) { levels.Add(level); }
                else if (levels[at].Price == price) { levels[at] = level; }
                else { levels.Insert(at, level); }
            }

            return true;
        }
    }

    /// <summary>Drops the book kept for a coin and subscribes again, which is answered with a new snapshot.</summary>
    private void RestartBook(string coin)
    {
        lock (_gate)
        {
            _books.Remove(coin);
            string subscription = HyperliquidChannels.Subscribe(HyperliquidChannels.L2, coin, null);
            if (!_subscriptions.Contains(subscription)) { return; }
            _ws?.SendText(HyperliquidChannels.Subscribe(HyperliquidChannels.L2, coin, null, subscribe: false));
            _ws?.SendText(subscription);
        }
    }

    private void PublishBook(string coin, BookLevels book, UnixNanos time)
    {
        Instrument? instrument = InstrumentFor(coin);
        if (instrument is null) { return; }

        UnixNanos received = Clock.Timestamp;
        ulong sequence = ++_bookSequence;
        List<OrderBookDelta> deltas = [OrderBookDelta.Clear(instrument.Id, sequence, time, received)];

        BookOrder? Side(List<BookLevel> levels, OrderSide side)
        {
            BookOrder? top = null;
            foreach (BookLevel row in levels)
            {
                if (!TryLevel(instrument, row.Price, row.Size, out var price, out var size)) { continue; }
                BookOrder level = new(side, price, size, (ulong)deltas.Count);
                top ??= level;
                deltas.Add(new OrderBookDelta(instrument.Id, BookAction.Add, level, RecordFlags.None, sequence, time, received));
            }

            return top;
        }

        BookOrder? bid = Side(book.Bids, OrderSide.Buy);
        BookOrder? ask = Side(book.Asks, OrderSide.Sell);
        if (bid is { } buy && ask is { } sell)
        {
            HandleData(new QuoteTick(instrument.Id, buy.Price, sell.Price, buy.Size, sell.Size, time, received));
        }

        HandleData(new OrderBookDeltas(instrument.Id, deltas, RecordFlags.Snapshot | RecordFlags.Last, sequence, time, received));
    }

    private readonly record struct BookLevel(decimal Price, decimal Size);

    /// <summary>Both sides of one book, best price first.</summary>
    private sealed record BookLevels(List<BookLevel> Bids, List<BookLevel> Asks);

    /// <summary>
    /// A candle, republished as it forms and never marked closed by the venue.
    /// <para>
    /// A successor confirms the held candle immediately. On quiet markets the clock can confirm it
    /// after a short grace period. Only candles actually seen on the wire are eligible.
    /// </para>
    /// </summary>
    private void HandleCandle(JsonElement d)
    {
        string coin = d.Str(HyperliquidChannels.CandleCoin);
        string interval = d.Str(HyperliquidChannels.CandleInterval);
        CandleSeries candleSeries;
        lock (_gate)
        {
            if (!_candleSubscriptions.TryGetValue(CandleKey(coin, interval), out candleSeries))
            {
                return;
            }
        }

        Instrument? instrument = InstrumentFor(coin);
        if (instrument is null)
        {
            return;
        }

        long openMs = d.Long(HyperliquidChannels.CandleOpenTime);
        UnixNanos close = new((openMs * UnixNanos.NanosPerMillisecond) + candleSeries.Spec.IntervalNanos);
        Bar bar = new(
            candleSeries,
            instrument.MakePrice(d.Dec(HyperliquidChannels.CandleOpen)),
            instrument.MakePrice(d.Dec(HyperliquidChannels.CandleHigh)),
            instrument.MakePrice(d.Dec(HyperliquidChannels.CandleLow)),
            instrument.MakePrice(d.Dec(HyperliquidChannels.CandleClose)),
            instrument.MakeQuantity(d.Dec(HyperliquidChannels.CandleVolume)),
            close,
            Clock.Timestamp);

        Bar? previous = null;
        lock (_gate)
        {
            if (!_candleSubscriptions.ContainsKey(CandleKey(candleSeries))) { return; }
            if (_minimumOpenMs.TryGetValue(candleSeries, out long minimumOpen) && openMs < minimumOpen)
            {
                return;
            }

            if (openMs > minimumOpen
                && _lastForming.TryGetValue(candleSeries, out Bar held))
            {
                previous = held;
            }

            _minimumOpenMs[candleSeries] = openMs;
            _lastForming[candleSeries] = bar;
        }

        if (previous is { } done)
        {
            HandleData(done);
        }

        if (_config.HandleRevisedBars)
        {
            HandleData(bar with { IsRevision = true });
        }
    }

    private async Task CloseCandlesAsync(CancellationToken ct)
    {
        using PeriodicTimer timer = new(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                if (!IsConnected) { continue; }
                UnixNanos now = Clock.Timestamp;
                List<Bar> due = [];
                lock (_gate)
                {
                    foreach (var (series, bar) in _lastForming.ToArray())
                    {
                        if (now.Value - bar.EventTime.Value >= 2 * UnixNanos.NanosPerSecond)
                        {
                            due.Add(bar);
                            _lastForming.Remove(series);
                            _minimumOpenMs[series] = bar.EventTime.ToMilliseconds();
                        }
                    }
                }

                foreach (Bar bar in due)
                {
                    if (ct.IsCancellationRequested) { return; }
                    try
                    {
                        HandleData(bar with { CreatedTime = now });
                    }
                    catch (Exception e)
                    {
                        Log.LogError(e, "Could not deliver a closed Hyperliquid candle");
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// Mark price, oracle price and funding, all in one object on one channel. The oracle price is the index this
    /// venue computes from other exchanges, so it is published as the index price; the mark is what a position is
    /// liquidated against.
    /// </summary>
    private void HandleAssetContext(JsonElement d)
    {
        Instrument? instrument = InstrumentFor(d.Str(HyperliquidChannels.Coin));
        if (instrument is null || !d.TryGetProperty(HyperliquidChannels.Context, out JsonElement ctx))
        {
            return;
        }

        UnixNanos ts = Clock.Timestamp;
        if (decimal.TryParse(ctx.Str(HyperliquidChannels.MarkPrice), NumberStyles.Float, CultureInfo.InvariantCulture, out var mark)
            && mark > 0m && instrument.MakePrice(mark) is { Value: > 0m } markPrice)
        {
            HandleData(new MarkPriceUpdate(instrument.Id, markPrice, ts, ts));
        }

        if (decimal.TryParse(ctx.Str(HyperliquidChannels.OraclePrice), NumberStyles.Float, CultureInfo.InvariantCulture, out var index)
            && index > 0m && instrument.MakePrice(index) is { Value: > 0m } indexPrice)
        {
            HandleData(new IndexPriceUpdate(instrument.Id, indexPrice, ts, ts));
        }

        if (decimal.TryParse(ctx.Str(HyperliquidChannels.Funding), NumberStyles.Float, CultureInfo.InvariantCulture, out var funding))
        {
            HandleData(new FundingRateUpdate(instrument.Id, funding, null, ts, ts));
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
                    SendResponse(rb, typeof(Bar), await FetchBarsAsync(rb, ct).ConfigureAwait(false));
                    break;

                case RequestFundingRates rf:
                    SendResponse(rf, typeof(FundingRateUpdate), await FetchFundingAsync(rf, ct).ConfigureAwait(false));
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
                    // Trade history among others: this venue publishes an account's own fills and no public trade
                    // history read at all, so recent trades can only be received live.
                    SendErrorResponse(command, $"{command.GetType().Name} is not supported by the Hyperliquid data client");
                    break;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.LogError(e, "Hyperliquid request {Request} failed", command.GetType().Name);
            SendErrorResponse(command, e.Message);
        }
    }

    private async Task<IReadOnlyList<IData>> FetchBarsAsync(RequestBars request, CancellationToken ct)
    {
        Instrument instrument = RequireLoaded(_instruments.Find(request.CandleSeries.MarketKey) ?? Services.Cache.Instrument(request.CandleSeries.MarketKey), request.CandleSeries.MarketKey);

        IReadOnlyList<Bar> bars = await HyperliquidHistory
            .FetchBarsAsync(_http, instrument, request.CandleSeries, request.Start, request.End, request.Limit, Clock.Timestamp, ct)
            .ConfigureAwait(false);

        return [.. bars.Cast<IData>()];
    }

    private async Task<IReadOnlyList<IData>> FetchFundingAsync(RequestFundingRates request, CancellationToken ct)
    {
        if (request.Limit is <= 0) { return []; }
        if (request.Start is null && request.Limit is { } recent)
        {
            return [.. await HyperliquidHistory.FetchRecentFundingAsync(
                _http, request.MarketKey, (request.End ?? Clock.Timestamp).ToMilliseconds(), recent, ct).ConfigureAwait(false)];
        }

        IReadOnlyList<FundingRateUpdate> rates = await HyperliquidHistory
            .FetchFundingRatesAsync(
                _http,
                request.MarketKey,
                request.Start?.ToMilliseconds(),
                request.End?.ToMilliseconds(),
                ct)
            .ConfigureAwait(false);

        var window = rates.Where(rate => (request.Start is not { } from || rate.EventTime >= from)
            && (request.End is not { } to || rate.EventTime <= to));
        if (request.Limit is { } limit)
        {
            window = request.Start is null ? window.TakeLast(limit) : window.Take(limit);
        }

        return [.. window.Cast<IData>()];
    }
}

/// <summary>
/// The socket's channels and the field names they answer with, named once so a typo is a compiler error.
/// <para>
/// A subscription is a message rather than a path or a topic string, and the reply arrives on a channel named after
/// the subscription type - so the channel field of a message is what says what it is, and the coin is inside the
/// payload rather than in the channel name.
/// </para>
/// </summary>
public static class HyperliquidChannels
{
    public const string ChannelField = "channel";
    public const string DataField = "data";

    /// <summary>Best bid and offer, which is a two-element array and not two named fields.</summary>
    public const string Bbo = "bbo";

    public const string Trades = "trades";

    /// <summary>
    /// The book, as a complete twenty-level snapshot and then the changes to it, about two a second. The venue's
    /// other book channel, <c>l2Book</c>, sends the whole book every time but only every several seconds.
    /// </summary>
    public const string L2 = "l2";

    public const string BookSnapshot = "s";
    public const string BookChange = "u";

    /// <summary>The same change as raw DEFLATE in base64, which is what a busy book is mostly sent as.</summary>
    public const string BookCompressedChange = "c";

    // Inside a change every name is one letter, and the coin a subscription to this channel names is one too.
    public const string ChangeCoin = "c";
    public const string ChangeTime = "t";
    public const string ChangedLevels = "l";
    public const string RemovedLevels = "r";
    public const string ChangePrice = "p";
    public const string ChangeSize = "s";

    public const string Candle = "candle";

    /// <summary>Mark, oracle, funding and open interest for one asset, as a snapshot every few seconds.</summary>
    public const string ActiveAssetCtx = "activeAssetCtx";

    /// <summary>The venue's echo of a subscription it accepted.</summary>
    public const string SubscriptionResponse = "subscriptionResponse";

    public const string Error = "error";

    public const string Coin = "coin";
    public const string Time = "time";
    public const string Price = "px";
    public const string Size = "sz";
    public const string Side = "side";
    public const string TradeId = "tid";
    public const string Levels = "levels";
    public const string Context = "ctx";
    public const string MarkPrice = "markPx";
    public const string OraclePrice = "oraclePx";
    public const string Funding = "funding";

    /// <summary>The aggressor side of a trade when the BUYER crossed. The venue writes it as one letter.</summary>
    public const string BuyAggressor = "B";

    // ----- the account's own streams -----
    //
    // Subscribed to by ADDRESS and nothing else. There is no handshake, no signature and no token: an arbitrary
    // address's order stream was subscribed to over a socket that had authenticated nothing, and the venue
    // acknowledged it. Measured. So a node can watch an account it cannot trade, and the key is needed only to
    // write - which is the reverse of every other venue here.

    /// <summary>What became of this account's orders.</summary>
    public const string OrderUpdates = "orderUpdates";

    /// <summary>What is subscribed to for the account's fills.</summary>
    public const string UserEvents = "userEvents";

    /// <summary>
    /// And where those messages ARRIVE, which is not what was subscribed to. A <c>userEvents</c> subscription is
    /// acknowledged as <c>userEvents</c> and its messages come back on <c>user</c> - measured. A client switching on
    /// the name it subscribed with receives every message and recognises none of them, which is a node that places
    /// orders and never hears that they filled.
    /// </summary>
    public const string UserEventsReply = "user";

    /// <summary>
    /// How many accounts one socket may follow. Measured: the sixteenth subscription came back "Cannot track more
    /// than 15 total users." This adapter follows one, so it is nowhere near - it is named because a host running
    /// several accounts through one process would find it, and would find it as a refused subscription rather than
    /// as an error.
    /// </summary>
    public const int MaxTrackedUsers = 15;

    public const string Fills = "fills";
    public const string Order = "order";
    public const string Cloid = "cloid";
    public const string Oid = "oid";
    public const string Status = "status";
    public const string StatusTimestamp = "statusTimestamp";
    public const string Timestamp = "timestamp";
    public const string Fee = "fee";
    public const string FeeToken = "feeToken";

    /// <summary>Whether this account was the taker on a fill, which is the liquidity side under another name.</summary>
    public const string Crossed = "crossed";

    /// <summary>The status a resting order has, and the only one seen on the live stream while this was written.</summary>
    public const string StatusOpen = "open";

    public const string StatusFilled = "filled";
    public const string StatusTriggered = "triggered";
    public const string StatusRejected = "rejected";

    /// <summary>
    /// What every ending status has in common. The venue cancels an order for several reasons it spells differently -
    /// a margin cancel, a reduce-only that no longer reduces, a delisting - and an unrecognised ending status would
    /// otherwise leave the order open in the node for ever.
    /// </summary>
    public const string CanceledMarker = "anceled";

    /// <summary>
    /// The subscriptions a trading node needs: what became of its orders, and what filled. Both keyed by the account
    /// address, and both readable without a key.
    /// </summary>
    public static IEnumerable<string> PrivateSubscriptions(string account)
    {
        yield return User(OrderUpdates, account);
        yield return User(UserEvents, account);
    }

    /// <summary>A subscription that names an account rather than a coin.</summary>
    public static string User(string channel, string account, bool subscribe = true)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("method", subscribe ? "subscribe" : "unsubscribe");
            writer.WriteStartObject("subscription");
            writer.WriteString("type", channel);
            writer.WriteString(HyperliquidReads.User, account);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    // A candle message uses single letters of its own and does NOT reuse the ones above: its coin is "s" where every
    // other channel says "coin", and its size field "v" is the volume rather than a resting size.
    public const string CandleCoin = "s";
    public const string CandleInterval = "i";
    public const string CandleOpenTime = "t";
    public const string CandleOpen = "o";
    public const string CandleHigh = "h";
    public const string CandleLow = "l";
    public const string CandleClose = "c";
    public const string CandleVolume = "v";

    /// <summary>
    /// A subscribe or unsubscribe message. Built here rather than by string interpolation at each call so that the
    /// SAME text is remembered for a reconnect as was sent first time: a reconnect that re-subscribes with a
    /// differently spelled but equivalent message leaves the client unable to tell whether it is subscribed.
    /// </summary>
    public static string Subscribe(string channel, string coin, string? interval, bool subscribe = true)
    {
        using MemoryStream stream = new();
        using (Utf8JsonWriter writer = new(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("method", subscribe ? "subscribe" : "unsubscribe");
            writer.WriteStartObject("subscription");
            writer.WriteString("type", channel);
            writer.WriteString(channel == L2 ? ChangeCoin : Coin, coin);
            if (interval is not null)
            {
                writer.WriteString("interval", interval);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
