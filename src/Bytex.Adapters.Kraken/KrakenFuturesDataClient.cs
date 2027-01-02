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
/// The shapes of Kraken's futures socket, version 1. Nothing about it is shared with the spot socket beyond being a
/// websocket: the spot one takes a <c>method</c> and a <c>params</c> object and answers with channels, and this one
/// takes an <c>event</c> and a <c>feed</c> and answers with feeds.
/// </summary>
internal static class KrakenFuturesStream
{
    /// <summary>
    /// The feed carrying best bid and ask, the mark and index prices, and the funding rate with the time of the next
    /// settlement - four kinds of data on one feed, which is why one subscription answers several commands.
    /// </summary>
    public const string TickerFeed = "ticker";

    /// <summary>The feed carrying matched trades, as a snapshot and then one message per trade.</summary>
    public const string TradeFeed = "trade";

    /// <summary>The feed carrying the book, as a snapshot and then one message per level that moves.</summary>
    public const string BookFeed = "book";

    /// <summary>
    /// The prefix of the candle feeds. The length is part of the feed NAME rather than a parameter -
    /// <c>candles_trade_1m</c> - so a client subscribes to a different feed per bar length.
    /// <para>
    /// <c>trade</c> is the only tick type worth subscribing to: the service also publishes mark and spot candles and
    /// their volume measured zero on every row, which would produce a bar whose volume is a lie rather than a bar
    /// with no volume.
    /// </para>
    /// </summary>
    public const string CandleFeedPrefix = "candles_" + KrakenFuturesVenue.TradeCandles + "_";

    /// <summary>The suffix the venue adds to a candle feed's name on the first message after subscribing.</summary>
    public const string SnapshotSuffix = "_snapshot";

    public static string CandleFeed(SamplingRule spec) => CandleFeedPrefix + KrakenFuturesVenue.Resolution(spec);

    public static string Subscribe(string feed, string? productId = null, bool subscribe = true) =>
        JsonSerializer.Serialize(productId is null
            ? new { @event = subscribe ? "subscribe" : "unsubscribe", feed }
            : (object)new { @event = subscribe ? "subscribe" : "unsubscribe", feed, product_ids = new[] { productId } });
}

/// <summary>
/// Market data from Kraken's futures platform: best bid and ask, matched trades, the top of the book, candles, and
/// the mark price and funding rate a perpetual is priced against. Bars come over the charts service.
/// <para>
/// A separate client from the spot one rather than a platform switch inside it, because the two share nothing but a
/// key shape. Different host, different message envelope, different subscription grammar, timestamps in
/// milliseconds where spot writes ISO-8601 instants, and candles stamped by their OPEN where spot stamps by the
/// close.
/// </para>
/// </summary>
public sealed class KrakenFuturesDataClient : DataClientBase
{
    /// <summary>How long after a candle's end the client waits for late updates before it calls the candle closed.</summary>
    private static readonly TimeSpan _closeGrace = TimeSpan.FromSeconds(2);

    private readonly KrakenDataClientConfig _config;
    private readonly KrakenHttp _http;
    private readonly KrakenFuturesInstrumentProvider _instruments;
    [Flags]
    private enum TickerInterest { None = 0, Quote = 1, Mark = 2, Funding = 4, Index = 8 }
    private readonly Dictionary<string, TickerInterest> _tickers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Feed, string? ProductId)> _subscriptions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CandleSeries> _candleBars = new(StringComparer.Ordinal);
    private readonly Dictionary<CandleSeries, Candle> _forming = new();
    private readonly Dictionary<MarketKey, Book> _books = new();
    private readonly object _gate = new();
    // A resubscription replays recent trades. Timestamps alone cannot distinguish
    // separate trades in the same millisecond. Retain the recent IDs across reconnects.
    private const int RecentTradesPerMarket = 4096;
    private readonly Dictionary<MarketKey, (HashSet<string> Ids, Queue<string> Order)> _recentTrades = [];
    private WebSocketClient? _ws;
    private CancellationTokenSource? _closer;

    private sealed record Candle(long OpenMs, decimal Open, decimal High, decimal Low, decimal Close, decimal Volume);

    private sealed class Book
    {
        public SortedDictionary<decimal, decimal> Bids { get; } = new(Comparer<decimal>.Create((a, b) => b.CompareTo(a)));

        public SortedDictionary<decimal, decimal> Asks { get; } = new();
    }

    public KrakenFuturesDataClient(ClientId clientId, KrakenDataClientConfig config, TradingRuntimeServices services)
        : base(clientId, KrakenVenue.Venue, services)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        if (_config.ProductType != KrakenProductType.Futures)
        {
            throw new ArgumentException(
                $"This client serves Kraken's futures platform and the configuration says {_config.ProductType}. "
                + "The spot platform is KrakenDataClient.",
                nameof(config));
        }

        _http = new KrakenHttp(config, Log);
        _instruments = new KrakenFuturesInstrumentProvider(_http, config.InstrumentProvider, Log);
    }

    public KrakenFuturesInstrumentProvider Instruments => _instruments;

    public override async Task ConnectAsync(CancellationToken ct)
    {
        await _instruments.InitializeAsync(ct).ConfigureAwait(false);
        foreach (Instrument instrument in _instruments.GetAll())
        {
            HandleInstrument(instrument);
        }

        _ws = new WebSocketClient(new WebSocketClientConfig
        {
            Url = new Uri(KrakenVenue.WsBase(_config) + KrakenFuturesVenue.WsPath),
        }, Log)
        {
            OnText = HandleMessageAsync,
            OnConnected = isReconnect =>
            {
                List<(string Feed, string? ProductId)> again;
                lock (_gate)
                {
                    again = _subscriptions.Values.ToList();
                }

                foreach ((string feed, string? productId) in again)
                {
                    _ws?.SendText(KrakenFuturesStream.Subscribe(feed, productId));
                }

                if (isReconnect)
                {
                    NotifyConnected();
                }

                return Task.CompletedTask;
            },
            OnDisconnected = reason =>
            {
                lock (_gate) { _books.Clear(); _forming.Clear(); }
                NotifyDisconnected(reason);
                return Task.CompletedTask;
            },
        };

        await _ws.ConnectAsync(ct).ConfigureAwait(false);
        _closer = new CancellationTokenSource();
        _ = CloseCandlesLoopAsync(_closer.Token);
        NotifyConnected();
    }

    public override async Task DisconnectAsync(CancellationToken ct)
    {
        _closer?.Cancel();
        lock (_gate) { _forming.Clear(); }
        _closer = null;
        if (_ws is not null)
        {
            await _ws.DisposeAsync().ConfigureAwait(false);
            _ws = null;
        }

        NotifyDisconnected("disconnect requested");
    }

    protected override void OnDispose()
    {
        _closer?.Cancel();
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

            // One feed answers four commands, because the venue puts the quote, the mark price, the index price and
            // the funding rate on it together. Asking for any of them asks for the same feed once.
            case SubscribeQuoteTicks q:
                Add(KrakenFuturesStream.TickerFeed, Raw(q.MarketKey), TickerInterest.Quote);
                break;
            case SubscribeIndexPrices i:
                Add(KrakenFuturesStream.TickerFeed, Raw(i.MarketKey), TickerInterest.Index);
                break;
            case SubscribeMarkPrices m:
                Add(KrakenFuturesStream.TickerFeed, Raw(m.MarketKey), TickerInterest.Mark);
                break;
            case SubscribeFundingRates f:
                Add(KrakenFuturesStream.TickerFeed, Raw(f.MarketKey), TickerInterest.Funding);
                break;

            case SubscribeTradeTicks t:
                Add(KrakenFuturesStream.TradeFeed, Raw(t.MarketKey));
                break;

            case SubscribeOrderBookDeltas d:
                Add(KrakenFuturesStream.BookFeed, Raw(d.MarketKey));
                break;

            case SubscribeBars b when b.CandleSeries.Spec.PriceType != PriceType.Last:
                Sink.OnSubscriptionFailed(ClientId, command, "Kraken trade candles require a last-price series.");
                break;
            case SubscribeBars b when b.CandleSeries.IsProvider:
                {
                    string feed = KrakenFuturesStream.CandleFeed(b.CandleSeries.Spec);
                    lock (_gate)
                    {
                        _candleBars[CandleKey(feed, Raw(b.CandleSeries.MarketKey))] = b.CandleSeries;
                    }

                    Add(feed, Raw(b.CandleSeries.MarketKey));
                    break;
                }

            default:
                Sink.OnSubscriptionFailed(ClientId, command, $"{command.GetType().Name} is not supported by the Kraken futures data client");
                break;
        }
    }

    public override Task UnsubscribeAsync(UnsubscribeCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        (string Feed, string ProductId)? target = command switch
        {
            UnsubscribeQuoteTicks q => (KrakenFuturesStream.TickerFeed, Raw(q.MarketKey)),
            UnsubscribeIndexPrices i => (KrakenFuturesStream.TickerFeed, Raw(i.MarketKey)),
            UnsubscribeMarkPrices m => (KrakenFuturesStream.TickerFeed, Raw(m.MarketKey)),
            UnsubscribeFundingRates f => (KrakenFuturesStream.TickerFeed, Raw(f.MarketKey)),
            UnsubscribeTradeTicks t => (KrakenFuturesStream.TradeFeed, Raw(t.MarketKey)),
            UnsubscribeOrderBookDeltas d => (KrakenFuturesStream.BookFeed, Raw(d.MarketKey)),
            UnsubscribeBars b => (KrakenFuturesStream.CandleFeed(b.CandleSeries.Spec), Raw(b.CandleSeries.MarketKey)),
            _ => null,
        };

        if (target is not { } t2)
        {
            return Task.CompletedTask;
        }

        bool removed;
        lock (_gate)
        {
            if (t2.Feed == KrakenFuturesStream.TickerFeed)
            {
                var departing = command switch
                {
                    UnsubscribeQuoteTicks => TickerInterest.Quote,
                    UnsubscribeIndexPrices => TickerInterest.Index,
                    UnsubscribeMarkPrices => TickerInterest.Mark,
                    _ => TickerInterest.Funding,
                };
                var remaining = _tickers.GetValueOrDefault(t2.ProductId) & ~departing;
                if (remaining != TickerInterest.None)
                {
                    _tickers[t2.ProductId] = remaining;
                    return Task.CompletedTask;
                }
                _tickers.Remove(t2.ProductId);
            }
            removed = _subscriptions.Remove(CandleKey(t2.Feed, t2.ProductId));
            if (command is UnsubscribeBars ub)
            {
                _candleBars.Remove(CandleKey(t2.Feed, t2.ProductId));
                _forming.Remove(ub.CandleSeries);
            }

            if (command is UnsubscribeOrderBookDeltas ud)
            {
                _books.Remove(ud.MarketKey);
            }
        }

        if (removed)
        {
            _ws?.SendText(KrakenFuturesStream.Subscribe(t2.Feed, t2.ProductId, subscribe: false));
        }

        return Task.CompletedTask;
    }

    private static string CandleKey(string feed, string productId) => feed + ":" + productId;

    private void Add(string feed, string productId, TickerInterest interest = TickerInterest.None)
    {
        bool added;
        lock (_gate)
        {
            if (interest != TickerInterest.None)
            {
                _tickers[productId] = _tickers.GetValueOrDefault(productId) | interest;
            }
            added = _subscriptions.TryAdd(CandleKey(feed, productId), (feed, productId));
        }

        if (added)
        {
            _ws?.SendText(KrakenFuturesStream.Subscribe(feed, productId));
        }
    }

    private static string Raw(MarketKey id) => KrakenFuturesVenue.ToRawSymbol(id);

    private Instrument? InstrumentFor(string rawSymbol)
    {
        MarketKey id = KrakenFuturesVenue.ToMarketKey(rawSymbol);
        return _instruments.Find(id) ?? Services.Cache.Instrument(id);
    }

    private Task HandleMessageAsync(string text)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;

            // An acknowledgement, an alert or the version banner. A refused subscription arrives as an alert with a
            // message and no feed at all - "Couldn't subscribe to invalid feed" - so there is nothing to correlate
            // it with beyond the order requests were sent in.
            if (root.Has("event"))
            {
                if (root.Str("event") == "alert")
                {
                    Log.LogWarning("Kraken futures stream alert: {Message}", root.Str("message"));
                }

                return Task.CompletedTask;
            }

            string feed = root.Str("feed");
            switch (feed)
            {
                case KrakenFuturesStream.TickerFeed:
                    HandleTicker(root);
                    break;

                case KrakenFuturesStream.TradeFeed:
                    HandleTrade(root);
                    break;

                case KrakenFuturesStream.TradeFeed + KrakenFuturesStream.SnapshotSuffix:
                    if (root.TryGetProperty("trades", out JsonElement trades) && trades.ValueKind == JsonValueKind.Array)
                    {
                        // Newest first in the snapshot, which is the opposite of the order everything downstream
                        // expects, so it is reversed before publishing.
                        foreach (JsonElement trade in trades.EnumerateArray().Reverse())
                        {
                            HandleTrade(trade);
                        }
                    }

                    break;

                case KrakenFuturesStream.BookFeed:
                    HandleBookDelta(root);
                    break;

                case KrakenFuturesStream.BookFeed + KrakenFuturesStream.SnapshotSuffix:
                    HandleBookSnapshot(root);
                    break;

                default:
                    if (feed.StartsWith(KrakenFuturesStream.CandleFeedPrefix, StringComparison.Ordinal))
                    {
                        HandleCandle(feed, root);
                    }

                    break;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            Log.LogWarning(e, "Kraken futures: unreadable stream message");
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// The ticker, which carries four different kinds of data. Two things about it are this platform's own: the
    /// funding rate appears twice, as an absolute charge per contract in <c>funding_rate</c> and as a fraction of
    /// notional in <c>relative_funding_rate</c>, and only the second is a rate; and the venue publishes the time of
    /// the NEXT settlement, which most venues do not, so a position's next charge can be priced rather than guessed.
    /// </summary>
    private void HandleTicker(JsonElement d)
    {
        if (InstrumentFor(d.Str("product_id")) is not { } instrument)
        {
            return;
        }

        UnixNanos ts = d.Ms("time");
        if (d.Dec("bid") > 0m && d.Dec("ask") > 0m && d.Dec("bid_size") > 0m && d.Dec("ask_size") > 0m)
        {
            HandleData(new QuoteTick(
                instrument.Id,
                instrument.MakePrice(d.Dec("bid")),
                instrument.MakePrice(d.Dec("ask")),
                instrument.MakeQuantity(d.Dec("bid_size")),
                instrument.MakeQuantity(d.Dec("ask_size")),
                ts,
                Clock.Timestamp));
        }

        if (d.Dec("markPrice") > 0m)
        {
            HandleData(new MarkPriceUpdate(instrument.Id, instrument.MakePrice(d.Dec("markPrice")), ts, Clock.Timestamp));
        }

        if (d.Dec("index") > 0m)
        {
            HandleData(new IndexPriceUpdate(instrument.Id, instrument.MakePrice(d.Dec("index")), ts, Clock.Timestamp));
        }

        // A perpetual ticker omits the current rates when zero. A partial tick without a settlement
        // time or one carrying a nonzero absolute rate alone does not establish a new relative rate.
        if (instrument.InstrumentClass != InstrumentClass.Swap)
        {
            return;
        }

        decimal rate = 0m;
        if (d.TryGetProperty("relative_funding_rate", out var relative))
        {
            if (!decimal.TryParse(relative.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out rate))
            {
                return;
            }
        }
        else if (d.Dec("next_funding_rate_time") <= 0m || d.Dec("funding_rate") != 0m)
        {
            return;
        }

        HandleData(new FundingRateUpdate(
            instrument.Id,
            rate,
            d.Has("next_funding_rate_time") ? d.Ms("next_funding_rate_time") : null,
            ts,
            Clock.Timestamp));
    }

    private void HandleTrade(JsonElement d)
    {
        if (InstrumentFor(d.Str("product_id")) is not { } instrument)
        {
            return;
        }

        if (d.Dec("price") <= 0m || d.Dec("qty") <= 0m) { return; }
        string uid = d.Str("uid");
        if (uid.Length != 0)
        {
            lock (_gate)
            {
                if (!_recentTrades.TryGetValue(instrument.Id, out var recent))
                {
                    recent = (new HashSet<string>(StringComparer.Ordinal), new Queue<string>());
                    _recentTrades.Add(instrument.Id, recent);
                }

                if (!recent.Ids.Add(uid)) { return; }
                recent.Order.Enqueue(uid);
                if (recent.Order.Count > RecentTradesPerMarket) { recent.Ids.Remove(recent.Order.Dequeue()); }
            }
        }

        HandleData(new TradeTick(
            instrument.Id,
            instrument.MakePrice(d.Dec("price")),
            instrument.MakeQuantity(d.Dec("qty")),
            d.Str("side") == "buy" ? AggressorSide.Buyer : AggressorSide.Seller,
            new TradeId(uid),
            d.Ms("time"),
            Clock.Timestamp));
    }

    private void HandleBookSnapshot(JsonElement d)
    {
        if (InstrumentFor(d.Str("product_id")) is not { } instrument)
        {
            return;
        }

        UnixNanos time = d.Ms("timestamp");
        UnixNanos received = Clock.Timestamp;
        ulong sequence = (ulong)d.Long("seq");
        Book book = new();
        Fill(book.Bids, d, "bids");
        Fill(book.Asks, d, "asks");
        lock (_gate)
        {
            if (!_subscriptions.ContainsKey(CandleKey(KrakenFuturesStream.BookFeed, d.Str("product_id")))) { return; }
            _books[instrument.Id] = book;
        }

        List<OrderBookDelta> changes = [OrderBookDelta.Clear(instrument.Id, sequence, time, received)];
        foreach (var (side, levels) in new[] { (OrderSide.Buy, book.Bids), (OrderSide.Sell, book.Asks) })
        {
            foreach (var (price, quantity) in levels)
            {
                BookOrder level = new(side, instrument.MakePrice(price), instrument.MakeQuantity(quantity), (ulong)changes.Count);
                changes.Add(new OrderBookDelta(instrument.Id, BookAction.Add, level, RecordFlags.None, sequence, time, received));
            }
        }

        PublishTop(instrument, time);
        HandleData(new OrderBookDeltas(instrument.Id, changes, RecordFlags.Snapshot | RecordFlags.Last, sequence, time, received));
    }

    /// <summary>
    /// One level of the book. The venue sends the side as a word, one price at a time, and a zero quantity means the
    /// level has gone - so a quote read straight off this message would report whichever level moved as the best.
    /// </summary>
    private void HandleBookDelta(JsonElement d)
    {
        if (InstrumentFor(d.Str("product_id")) is not { } instrument)
        {
            return;
        }

        OrderSide direction = d.Str("side") == "buy" ? OrderSide.Buy : OrderSide.Sell;
        decimal price = d.Dec("price");
        decimal quantity = d.Dec("qty");
        if (price <= 0m || quantity < 0m) { return; }
        lock (_gate)
        {
            if (!_subscriptions.ContainsKey(CandleKey(KrakenFuturesStream.BookFeed, d.Str("product_id")))
                || !_books.TryGetValue(instrument.Id, out Book? book)) { return; }
            SortedDictionary<decimal, decimal> side = direction == OrderSide.Buy ? book.Bids : book.Asks;
            if (quantity == 0m) { side.Remove(price); }
            else { side[price] = quantity; }
        }

        UnixNanos time = d.Ms("timestamp");
        UnixNanos received = Clock.Timestamp;
        ulong sequence = (ulong)d.Long("seq");
        BookOrder level = new(direction, instrument.MakePrice(price), instrument.MakeQuantity(quantity), 1);
        BookAction action = quantity == 0m ? BookAction.Delete : BookAction.Update;
        OrderBookDelta delta = new(instrument.Id, action, level, RecordFlags.Last, sequence, time, received);
        PublishTop(instrument, time);
        HandleData(new OrderBookDeltas(instrument.Id, [delta], RecordFlags.Last, sequence, time, received));
    }

    private static void Fill(SortedDictionary<decimal, decimal> side, JsonElement d, string name)
    {
        if (!d.TryGetProperty(name, out JsonElement levels) || levels.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (JsonElement level in levels.EnumerateArray())
        {
            decimal qty = level.Dec("qty");
            decimal price = level.Dec("price");
            if (qty > 0m && price > 0m)
            {
                side[price] = qty;
            }
        }
    }

    private void PublishTop(Instrument instrument, UnixNanos ts)
    {
        decimal bid;
        decimal bidQty;
        decimal ask;
        decimal askQty;
        lock (_gate)
        {
            if (!_books.TryGetValue(instrument.Id, out Book? book) || book.Bids.Count == 0 || book.Asks.Count == 0)
            {
                return;
            }

            (bid, bidQty) = (book.Bids.First().Key, book.Bids.First().Value);
            (ask, askQty) = (book.Asks.First().Key, book.Asks.First().Value);
        }

        HandleData(new QuoteTick(
            instrument.Id,
            instrument.MakePrice(bid),
            instrument.MakePrice(ask),
            instrument.MakeQuantity(bidQty),
            instrument.MakeQuantity(askQty),
            ts,
            Clock.Timestamp));
    }

    /// <summary>
    /// A candle. The venue stamps it with the interval's OPEN in milliseconds - the opposite of the spot socket,
    /// which stamps the close - so the close is computed here and a bar carries the close as every stored bar does.
    /// <para>
    /// The message arrives under two feed names: the first one after subscribing is <c>..._snapshot</c> and the rest
    /// are the plain feed, and both carry the same single candle. So the suffix is stripped to find which bar type
    /// the message belongs to, and a client that matched the feed name exactly would ignore the first candle of
    /// every subscription.
    /// </para>
    /// </summary>
    private void HandleCandle(string feed, JsonElement root)
    {
        if (!root.TryGetProperty("candle", out JsonElement c))
        {
            return;
        }

        string plain = feed.EndsWith(KrakenFuturesStream.SnapshotSuffix, StringComparison.Ordinal)
            ? feed[..^KrakenFuturesStream.SnapshotSuffix.Length]
            : feed;

        CandleSeries candleSeries;
        lock (_gate)
        {
            if (!_candleBars.TryGetValue(CandleKey(plain, root.Str("product_id")), out candleSeries))
            {
                return;
            }
        }

        Candle update = new(c.Long("time"), c.Dec("open"), c.Dec("high"), c.Dec("low"), c.Dec("close"), c.Dec("volume"));
        if (!KrakenHistory.ValidRange(update.Open, update.High, update.Low, update.Close) || update.Volume < 0m) { return; }
        Candle? closed = null;
        lock (_gate)
        {
            if (_forming.TryGetValue(candleSeries, out Candle? current))
            {
                if (update.OpenMs < current.OpenMs)
                {
                    return;
                }

                if (update.OpenMs > current.OpenMs)
                {
                    closed = current;
                }
            }

            _forming[candleSeries] = update;
        }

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

        UnixNanos close = new((candle.OpenMs * UnixNanos.NanosPerMillisecond) + candleSeries.Spec.IntervalNanos);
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
    /// Closes a candle whose interval has passed, as the spot client does and for the same reason: the venue sends
    /// nothing for an interval with no trade in it, so a quiet stretch would leave the last candle unpublished.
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
                        long end = (candle.OpenMs * UnixNanos.NanosPerMillisecond) + candleSeries.Spec.IntervalNanos;
                        if (candle.OpenMs <= 0 || now < end + grace)
                        {
                            continue;
                        }

                        due.Add((candleSeries, candle));
                        _forming[candleSeries] = new Candle(
                            end / UnixNanos.NanosPerMillisecond,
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
                case RequestFundingRates rf:
                    SendResponse(rf, typeof(FundingRateUpdate), await FundingAsync(rf, ct).ConfigureAwait(false));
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
                    SendErrorResponse(command, $"{command.GetType().Name} is not supported by the Kraken futures data client");
                    break;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.LogError(e, "Kraken futures request {Request} failed", command.GetType().Name);
            SendErrorResponse(command, e.Message);
        }
    }

    private async Task<IReadOnlyList<IData>> BarsAsync(RequestBars request, CancellationToken ct)
    {
        Instrument instrument = RequireLoaded((_instruments.Find(request.CandleSeries.MarketKey) ?? Services.Cache.Instrument(request.CandleSeries.MarketKey)), request.CandleSeries.MarketKey);

        IReadOnlyList<Bar> bars = await KrakenHistory
            .FetchBarsAsync(_http, instrument, request.CandleSeries, request.Start, request.End, request.Limit, Clock.Timestamp, ct)
            .ConfigureAwait(false);

        return [.. bars.Cast<IData>()];
    }

    private async Task<IReadOnlyList<IData>> FundingAsync(RequestFundingRates request, CancellationToken ct)
    {
        IReadOnlyList<FundingRateUpdate> rates = await KrakenHistory
            .FetchFundingRatesAsync(_http, request.MarketKey, request.Start, request.End, request.Limit, ct)
            .ConfigureAwait(false);

        return [.. rates.Cast<IData>()];
    }
}
