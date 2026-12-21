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

namespace Bytex.Adapters.Binance;

/// <summary>
/// Market data from a Binance spot, USDⓈ-margined or coin-margined market: streaming quotes, trades, bars, book
/// deltas, mark prices, and historical requests.
/// </summary>
public sealed class BinanceDataClient : DataClientBase
{
    private readonly BinanceDataClientConfig _config;
    private readonly BinanceHttp _http;
    private readonly BinanceInstrumentProvider _instruments;
    private sealed class DepthStream(int depth)
    {
        public int Depth { get; } = depth;
        public ulong? Sequence { get; set; }
        public List<OrderBookDeltas> Pending { get; } = [];
        public bool Overflow { get; set; }
    }

    private readonly object _subscriptions = new();
    private readonly Dictionary<MarketKey, DepthStream> _books = new();
    private readonly HashSet<(MarketKey Id, Type Kind)> _markConsumers = [];
    private readonly HashSet<string> _streams = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CandleSeries> _klineStreams = new(StringComparer.Ordinal);
    private WebSocketClient? _ws;
    private WebSocketClient? _wsMarket;
    private int _requestId;

    public BinanceDataClient(ClientId clientId, BinanceDataClientConfig config, TradingRuntimeServices services)
        : base(clientId, BinanceVenue.Venue, services)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _http = new BinanceHttp(config, Log);
        _instruments = new BinanceInstrumentProvider(_http, config.AccountType, config.InstrumentProvider, Log);
    }

    public BinanceInstrumentProvider Instruments => _instruments;

    public override async Task ConnectAsync(CancellationToken ct)
    {
        await _instruments.InitializeAsync(ct).ConfigureAwait(false);
        foreach (Instrument instrument in _instruments.GetAll())
        {
            HandleInstrument(instrument);
        }

        // USDⓈ-M futures serve market data on two routes: /public carries book tickers, trades and depth; /market carries
        // klines, mark prices and aggregated trades. The unrouted path still accepts a subscription to the latter but never
        // delivers it. Spot has a single route.
        //
        // So does the coin-margined family, and that was measured rather than taken from its sibling. Its unrouted
        // /stream was subscribed to all six stream kinds this client uses - book ticker, trade, aggTrade, kline,
        // mark price and depth - three times for twenty-five seconds each on 2026-09-25, and all six delivered on
        // every run. Splitting it anyway would open a second socket for nothing, and a second socket is a second
        // thing that can drop and leave a healthy client marked disconnected.
        bool split = _config.AccountType == BinanceAccountType.UsdMFutures;
        string wsBase = BinanceVenue.WsBase(_config);
        _ws = CreateSocket(wsBase + (split ? "/public/stream" : "/stream"), market: false);
        await _ws.ConnectAsync(ct).ConfigureAwait(false);
        if (split)
        {
            _wsMarket = CreateSocket(wsBase + "/market/stream", market: true);
            await _wsMarket.ConnectAsync(ct).ConfigureAwait(false);
        }

        NotifyConnected();
    }

    private WebSocketClient CreateSocket(string url, bool market) => new(new WebSocketClientConfig { Url = new Uri(url) }, Log)
    {
        OnText = HandleMessageAsync,
        OnConnected = async isReconnect =>
        {
            if (isReconnect)
            {
                List<(MarketKey Id, DepthStream Book)> refresh = [];
                lock (_subscriptions)
                {
                    List<string> streams = _streams.Where(s => IsMarketStream(s) == market).ToList();
                    if (!market)
                    {
                        foreach (var (id, prior) in _books.ToArray())
                        {
                            var next = new DepthStream(prior.Depth);
                            _books[id] = next;
                            refresh.Add((id, next));
                        }
                    }
                    if (streams.Count > 0) { SendSubscribe(streams); }
                }

                foreach (var (id, book) in refresh)
                {
                    try
                    {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                        await SendBookSnapshotAsync(id, book, timeout.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Log.LogWarning(ex, "Binance book {Market} remains paused until a fresh snapshot is available", id);
                    }
                }
            }

            // A drop marks the client disconnected; the socket then reconnects by itself, and without this the client would
            // stay marked disconnected for the rest of its life while data flows. On futures both routes have to be up.
            if (isReconnect && _ws is { IsConnected: true } && (_wsMarket is null || _wsMarket.IsConnected))
            {
                NotifyConnected();
            }
        },
        OnDisconnected = reason =>
        {
            NotifyDisconnected(reason);
            return Task.CompletedTask;
        },
    };

    private bool IsMarketStream(string stream) =>
        _wsMarket is not null && (stream.Contains("@kline_", StringComparison.Ordinal) || stream.Contains("@markPrice", StringComparison.Ordinal) || stream.Contains("@aggTrade", StringComparison.Ordinal));

    public override async Task DisconnectAsync(CancellationToken ct)
    {
        if (_ws is not null)
        {
            await _ws.DisposeAsync().ConfigureAwait(false);
            _ws = null;
        }

        if (_wsMarket is not null)
        {
            await _wsMarket.DisposeAsync().ConfigureAwait(false);
            _wsMarket = null;
        }

        NotifyDisconnected("disconnect requested");
    }

    protected override void OnDispose()
    {
        _ws?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _wsMarket?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _http.Dispose();
    }

    // ----- Subscriptions -----

    public override async Task SubscribeAsync(SubscribeCommand command, CancellationToken ct)
    {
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
                AddStream($"{Lower(q.MarketKey)}@bookTicker");
                break;
            case SubscribeTradeTicks t:
                AddStream($"{Lower(t.MarketKey)}@trade");
                break;
            case SubscribeBars seconds when BinanceVenue.IsFutures(_config.AccountType)
                && seconds.CandleSeries.Spec.Aggregation == SamplingMethod.Second:
                Sink.OnSubscriptionFailed(ClientId, command, "Binance one-second candles are available on spot only.");
                break;
            case SubscribeBars b when b.CandleSeries.IsProvider && b.CandleSeries.Spec.PriceType == PriceType.Last:
                {
                    string stream = $"{Lower(b.CandleSeries.MarketKey)}@kline_{BinanceVenue.Interval(b.CandleSeries.Spec)}";
                    lock (_subscriptions) { _klineStreams[stream] = b.CandleSeries; }
                    AddStream(stream);
                    break;
                }

            case SubscribeOrderBookDeltas d:
                DepthStream book = new(d.Depth);
                lock (_subscriptions)
                {
                    _books[d.MarketKey] = book;
                    AddStream($"{Lower(d.MarketKey)}@depth@{BinanceVenue.BookStreamInterval}");
                }
                await SendBookSnapshotAsync(d.MarketKey, book, ct).ConfigureAwait(false);
                break;
            // One stream carries all three on either futures family: measured on the coin-margined host, a
            // markPriceUpdate frame arrives each second with the mark price in p, the index price in i and the
            // funding rate in r, exactly as on the USD-margined one. Spot has none of the three to subscribe to.
            case SubscribeMarkPrices m when BinanceVenue.IsFutures(_config.AccountType):
                AddMarkConsumer(m.MarketKey, command.GetType());
                break;
            case SubscribeIndexPrices i when BinanceVenue.IsFutures(_config.AccountType):
                AddMarkConsumer(i.MarketKey, command.GetType());
                break;
            case SubscribeFundingRates f when BinanceVenue.IsFutures(_config.AccountType):
                AddMarkConsumer(f.MarketKey, command.GetType());
                break;
            default:
                Sink.OnSubscriptionFailed(ClientId, command, $"{command.GetType().Name} is not supported by the Binance {_config.AccountType} data client");
                break;
        }
    }

    private void AddMarkConsumer(MarketKey id, Type kind)
    {
        lock (_subscriptions)
        {
            _markConsumers.Add((id, kind));
            AddStream($"{Lower(id)}@markPrice@1s");
        }
    }

    private string? ReleaseMarkConsumer(MarketKey id, Type kind) =>
        _markConsumers.Remove((id, kind)) && !_markConsumers.Any(x => x.Id == id)
            ? $"{Lower(id)}@markPrice@1s" : null;

    public override Task UnsubscribeAsync(UnsubscribeCommand command, CancellationToken ct)
    {
        lock (_subscriptions)
        {
            string? stream = command switch
            {
                UnsubscribeQuoteTicks q => $"{Lower(q.MarketKey)}@bookTicker",
                UnsubscribeTradeTicks t => $"{Lower(t.MarketKey)}@trade",
                UnsubscribeBars b when b.CandleSeries.Spec.PriceType == PriceType.Last => $"{Lower(b.CandleSeries.MarketKey)}@kline_{BinanceVenue.Interval(b.CandleSeries.Spec)}",
                UnsubscribeOrderBookDeltas d => $"{Lower(d.MarketKey)}@depth@{BinanceVenue.BookStreamInterval}",
                UnsubscribeMarkPrices m => ReleaseMarkConsumer(m.MarketKey, typeof(SubscribeMarkPrices)),
                UnsubscribeIndexPrices i => ReleaseMarkConsumer(i.MarketKey, typeof(SubscribeIndexPrices)),
                UnsubscribeFundingRates f => ReleaseMarkConsumer(f.MarketKey, typeof(SubscribeFundingRates)),
                _ => null,
            };

            if (stream is not null && _streams.Remove(stream))
            {
                if (command is UnsubscribeOrderBookDeltas book) { _books.Remove(book.MarketKey); }
                _klineStreams.Remove(stream);
                Send(IsMarketStream(stream), new { method = "UNSUBSCRIBE", @params = new[] { stream }, id = Interlocked.Increment(ref _requestId) });
            }
        }

        return Task.CompletedTask;
    }

    private void AddStream(string stream)
    {
        lock (_subscriptions)
        {
            if (_streams.Add(stream)) { SendSubscribe([stream]); }
        }
    }

    private void SendSubscribe(IReadOnlyList<string> streams)
    {
        foreach (IGrouping<bool, string> route in streams.GroupBy(IsMarketStream))
        {
            Send(route.Key, new { method = "SUBSCRIBE", @params = route.ToList(), id = Interlocked.Increment(ref _requestId) });
        }
    }

    private void Send(bool market, object message) => (market ? _wsMarket : _ws)?.SendText(JsonSerializer.Serialize(message));

    private static string Lower(MarketKey id) => BinanceVenue.ToRawSymbol(id).ToLowerInvariant();

    private MarketKey? Resolve(string rawSymbol)
    {
        MarketKey id = BinanceVenue.ToMarketKey(rawSymbol, _config.AccountType);
        if (_instruments.Find(id) is not null)
        {
            return id;
        }

        return Services.Cache.Instrument(id) is not null ? id : null;
    }

    private Instrument? InstrumentFor(string rawSymbol)
    {
        MarketKey? id = Resolve(rawSymbol);
        return id is null ? null : _instruments.Find(id.Value) ?? Services.Cache.Instrument(id.Value);
    }

    // ----- Stream handling -----

    private Task HandleMessageAsync(string text)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("data", out JsonElement data))
            {
                return Task.CompletedTask; // subscription acknowledgements
            }

            string stream = root.Str("stream");
            if (stream.EndsWith("@bookTicker", StringComparison.Ordinal))
            {
                HandleBookTicker(data);
            }
            else if (stream.EndsWith("@trade", StringComparison.Ordinal))
            {
                HandleTrade(data);
            }
            else if (stream.Contains("@kline_", StringComparison.Ordinal))
            {
                HandleKline(stream, data);
            }
            else if (stream.Contains("@depth", StringComparison.Ordinal))
            {
                HandleDepth(data);
            }
            else if (stream.Contains("@markPrice", StringComparison.Ordinal))
            {
                HandleMarkPrice(data);
            }
        }
        catch (Exception e)
        {
            Log.LogWarning(e, "Failed to parse Binance message: {Text}", LogText.Truncate(text, LogText.MaxMessageLength));
        }

        return Task.CompletedTask;
    }

    private void HandleBookTicker(JsonElement d)
    {
        Instrument? instrument = InstrumentFor(d.Str("s"));
        if (instrument is null)
        {
            return;
        }

        UnixNanos now = Clock.Timestamp;
        UnixNanos eventTime = d.Has("E") ? d.Ms("E") : now;
        HandleData(new QuoteTick(instrument.Id, instrument.MakePrice(d.Dec("b")), instrument.MakePrice(d.Dec("a")),
            instrument.MakeQuantity(d.Dec("B")), instrument.MakeQuantity(d.Dec("A")), eventTime, now));
    }

    private void HandleTrade(JsonElement d)
    {
        Instrument? instrument = InstrumentFor(d.Str("s"));
        if (instrument is null)
        {
            return;
        }

        bool buyerIsMaker = d.Bool("m");
        HandleData(new TradeTick(instrument.Id, instrument.MakePrice(d.Dec("p")), instrument.MakeQuantity(d.Dec("q")),
            buyerIsMaker ? AggressorSide.Seller : AggressorSide.Buyer, new TradeId(d.Long("t").ToString(CultureInfo.InvariantCulture)), d.Ms("T"), Clock.Timestamp));
    }

    private void HandleKline(string stream, JsonElement d)
    {
        CandleSeries candleSeries;
        lock (_subscriptions)
        {
            if (!_klineStreams.TryGetValue(stream, out candleSeries)) { return; }
        }

        JsonElement k = d.GetProperty("k");
        bool closed = k.Bool("x");
        if (!closed && !_config.HandleRevisedBars)
        {
            return;
        }

        Instrument? instrument = InstrumentFor(k.Str("s"));
        if (instrument is null)
        {
            return;
        }

        HandleData(new Bar(candleSeries, instrument.MakePrice(k.Dec("o")), instrument.MakePrice(k.Dec("h")), instrument.MakePrice(k.Dec("l")), instrument.MakePrice(k.Dec("c")),
            instrument.MakeQuantity(k.Dec("v")), UnixNanos.FromMilliseconds(k.Long("T") + 1), Clock.Timestamp, IsRevision: !closed));
    }

    private void HandleDepth(JsonElement d)
    {
        Instrument? instrument = InstrumentFor(d.Str("s"));
        if (instrument is null)
        {
            return;
        }

        UnixNanos eventTime = d.Has("E") ? d.Ms("E") : Clock.Timestamp;
        ulong sequence = (ulong)d.Long("u");
        List<OrderBookDelta> deltas = new();
        ulong orderId = 0;
        foreach (JsonElement level in d.GetProperty("b").EnumerateArray())
        {
            deltas.Add(Delta(instrument, OrderSide.Buy, level, sequence, eventTime, ++orderId));
        }

        foreach (JsonElement level in d.GetProperty("a").EnumerateArray())
        {
            deltas.Add(Delta(instrument, OrderSide.Sell, level, sequence, eventTime, ++orderId));
        }

        if (deltas.Count > 0)
        {
            var update = new OrderBookDeltas(instrument.Id, deltas, RecordFlags.Last, sequence, eventTime, Clock.Timestamp);
            lock (_subscriptions)
            {
                if (!_books.TryGetValue(instrument.Id, out var book) || book.Overflow) { return; }
                if (!book.Sequence.HasValue)
                {
                    // A snapshot request may race stream delivery. Only the portion newer
                    // than the snapshot can be applied, and only to this subscription.
                    if (book.Pending.Count >= 4096)
                    {
                        book.Pending.Clear();
                        book.Overflow = true;
                        Log.LogWarning("Binance book {Market} exceeded the pending depth limit", instrument.Id);
                    }
                    else { book.Pending.Add(update); }
                    return;
                }
                ApplyIfNewer(book, update);
            }
        }
    }

    private OrderBookDelta Delta(Instrument instrument, OrderSide side, JsonElement level, ulong sequence, UnixNanos eventTime, ulong orderId)
    {
        decimal price = level[0].DecValue();
        decimal size = level[1].DecValue();
        BookAction action = size == 0m ? BookAction.Delete : BookAction.Update;
        return new OrderBookDelta(instrument.Id, action, new BookOrder(side, instrument.MakePrice(price), instrument.MakeQuantity(size), orderId), RecordFlags.None, sequence, eventTime, Clock.Timestamp);
    }

    private void HandleMarkPrice(JsonElement d)
    {
        Instrument? instrument = InstrumentFor(d.Str("s"));
        if (instrument is null)
        {
            return;
        }

        UnixNanos eventTime = d.Ms("E");
        UnixNanos now = Clock.Timestamp;
        HandleData(new MarkPriceUpdate(instrument.Id, instrument.MakePrice(d.Dec("p")), eventTime, now));
        if (d.Has("i"))
        {
            HandleData(new IndexPriceUpdate(instrument.Id, instrument.MakePrice(d.Dec("i")), eventTime, now));
        }

        if (instrument.InstrumentClass == InstrumentClass.Swap && d.Has("r") && d.Has("T") && d.Long("T") > 0)
        {
            HandleData(new FundingRateUpdate(instrument.Id, d.Dec("r"), d.Has("T") ? d.Ms("T") : null, eventTime, now));
        }
    }

    private void ApplyIfNewer(DepthStream book, OrderBookDeltas update)
    {
        if (update.Sequence <= book.Sequence) { return; }
        book.Sequence = update.Sequence;
        HandleData(update);
    }

    private async Task SendBookSnapshotAsync(MarketKey marketKey, DepthStream book, CancellationToken ct)
    {
        int depth = book.Depth <= 0 ? BinanceVenue.DefaultBookDepth : Math.Min(book.Depth, BinanceVenue.MaxBookDepth);
        if (BinanceVenue.IsFutures(_config.AccountType))
        {
            depth = depth switch { <= 5 => 5, <= 10 => 10, <= 20 => 20, <= 50 => 50, <= 100 => 100, <= 500 => 500, _ => 1000 };
        }

        Instrument? instrument = _instruments.Find(marketKey) ?? Services.Cache.Instrument(marketKey);
        if (instrument is null)
        {
            return;
        }

        Dictionary<string, string> query = new()
        {
            ["symbol"] = BinanceVenue.ToRawSymbol(marketKey),
            ["limit"] = depth.ToString(CultureInfo.InvariantCulture),
        };
        using JsonDocument doc = await _http.GetPublicAsync(_http.Prefix + "/depth", query, BinanceVenue.Weights.BookSnapshot, ct).ConfigureAwait(false);
        JsonElement root = doc.RootElement;
        ulong sequence = (ulong)root.Long("lastUpdateId");
        UnixNanos now = Clock.Timestamp;
        List<OrderBookDelta> deltas = [OrderBookDelta.Clear(marketKey, sequence, now, now)];
        ulong orderId = 0;
        foreach (JsonElement level in root.GetProperty("bids").EnumerateArray())
        {
            deltas.Add(new OrderBookDelta(marketKey, BookAction.Add, new BookOrder(OrderSide.Buy, instrument.MakePrice(level[0].DecValue()), instrument.MakeQuantity(level[1].DecValue()), ++orderId), RecordFlags.None, sequence, now, now));
        }

        foreach (JsonElement level in root.GetProperty("asks").EnumerateArray())
        {
            deltas.Add(new OrderBookDelta(marketKey, BookAction.Add, new BookOrder(OrderSide.Sell, instrument.MakePrice(level[0].DecValue()), instrument.MakeQuantity(level[1].DecValue()), ++orderId), RecordFlags.None, sequence, now, now));
        }

        lock (_subscriptions)
        {
            if (book.Overflow || !_books.TryGetValue(marketKey, out var active) || active != book) { return; }
            book.Sequence = sequence;
            HandleData(new OrderBookDeltas(marketKey, deltas, RecordFlags.Snapshot | RecordFlags.Last, sequence, now, now));
            foreach (var queued in book.Pending) { ApplyIfNewer(book, queued); }
            book.Pending.Clear();
        }
    }

    // ----- Historical requests -----

    public override async Task RequestAsync(RequestCommand command, CancellationToken ct)
    {
        try
        {
            switch (command)
            {
                case RequestInstrument ri:
                    await _instruments.LoadAsync(ri.MarketKey, ct).ConfigureAwait(false);
                    SendResponse(ri, typeof(Instrument), _instruments.Find(ri.MarketKey) is { } inst ? [new InstrumentData(inst)] : []);
                    break;
                case RequestInstruments ris:
                    await _instruments.LoadAllAsync(ct).ConfigureAwait(false);
                    foreach (Instrument instrument in _instruments.GetAll())
                    {
                        HandleInstrument(instrument);
                    }

                    SendResponse(ris, typeof(Instrument), _instruments.GetAll().Select(i => (IData)new InstrumentData(i)).ToList());
                    break;
                case RequestBars rb:
                    SendResponse(rb, typeof(Bar), await FetchBarsAsync(rb, ct).ConfigureAwait(false));
                    break;
                case RequestTradeTicks rt:
                    SendResponse(rt, typeof(TradeTick), await FetchTradesAsync(rt, ct).ConfigureAwait(false));
                    break;
                case RequestFundingRates rf:
                    SendResponse(rf, typeof(FundingRateUpdate), await FetchFundingRatesAsync(rf, ct).ConfigureAwait(false));
                    break;
                default:
                    SendErrorResponse(command, $"{command.GetType().Name} is not supported by the Binance data client");
                    break;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.LogError(e, "Binance request {Request} failed", command.GetType().Name);
            SendErrorResponse(command, e.Message);
        }
    }

    /// <summary>
    /// The candle history the venue holds. The paging, the direction it is walked and the page sizes live in
    /// <see cref="BinanceHistory"/>, which a catalog download calls as well, so stored bars and a node's bars come
    /// from one piece of code rather than two that agree until the venue changes a default.
    /// </summary>
    private async Task<IReadOnlyList<IData>> FetchBarsAsync(RequestBars request, CancellationToken ct)
    {
        Instrument instrument = RequireLoaded(_instruments.Find(request.CandleSeries.MarketKey) ?? Services.Cache.Instrument(request.CandleSeries.MarketKey), request.CandleSeries.MarketKey);

        return [.. await BinanceHistory.FetchBarsAsync(_http, instrument, request.CandleSeries, request.Start, request.End, request.Limit, Clock.Timestamp, ct).ConfigureAwait(false)];
    }

    /// <summary>
    /// The funding a perpetual has charged. The paging and ordering live in <see cref="BinanceHistory"/>, which a
    /// catalog download calls as well, so stored rates and a node's rates come from one piece of code. A spot client
    /// has nothing to answer with: spot pays no funding, and the endpoint is not on its host.
    /// </summary>
    private async Task<IReadOnlyList<IData>> FetchFundingRatesAsync(RequestFundingRates request, CancellationToken ct)
    {
        if (_config.AccountType == BinanceAccountType.Spot)
        {
            Log.LogWarning("Funding rates were asked of a spot client; spot instruments pay no funding");
            return [];
        }

        IReadOnlyList<FundingRateUpdate> rates = await BinanceHistory.FetchFundingRatesAsync(
            _http,
            request.MarketKey,
            request.Start is { } start ? CeilingMilliseconds(start) : null,
            request.End?.ToMilliseconds(),
            request.Limit,
            ct).ConfigureAwait(false);
        return rates.Cast<IData>().ToList();
    }

    private static long CeilingMilliseconds(UnixNanos time) =>
        (long)decimal.Ceiling(time.Value / (decimal)UnixNanos.NanosPerMillisecond);

    private async Task<IReadOnlyList<IData>> FetchTradesAsync(RequestTradeTicks request, CancellationToken ct)
    {
        Instrument instrument = RequireLoaded(_instruments.Find(request.MarketKey) ?? Services.Cache.Instrument(request.MarketKey), request.MarketKey);

        if (request.Limit is <= 0 || (request.Start is { } lower && request.End is { } upper
            && CeilingMilliseconds(lower) > upper.ToMilliseconds())) { return []; }
        return _config.UseAggTrades
            ? await FetchAggTradesAsync(instrument, request, ct).ConfigureAwait(false)
            : await FetchRecentTradesAsync(instrument, request, ct).ConfigureAwait(false);
    }

    private static (TradeTick Trade, long Id) ParseTrade(Instrument instrument, JsonElement t)
    {
        bool buyerIsMaker = t.Bool("m") || t.Bool("isBuyerMaker");
        long id = t.Has("a") ? t.Long("a") : t.Long("id");
        UnixNanos ts = t.Has("T") ? t.Ms("T") : t.Ms("time");
        return (new TradeTick(instrument.Id, instrument.MakePrice(t.Has("p") ? t.Dec("p") : t.Dec("price")), instrument.MakeQuantity(t.Has("q") ? t.Dec("q") : t.Dec("qty")),
            buyerIsMaker ? AggressorSide.Seller : AggressorSide.Buyer, new TradeId(id.ToString(CultureInfo.InvariantCulture)), ts, ts), id);
    }

    /// <summary>
    /// Aggregated trades, paged. One page is a thousand rows, and a window or a limit larger than that used to
    /// come back as its first (or last) thousand with nothing saying the rest was missing - the silent truncation
    /// the bar and funding histories page to avoid. A start-anchored window is walked forwards by aggregate id;
    /// <c>endTime</c> is not sent with it, because the venue refuses a start/end pair an hour or more apart and
    /// the end is filtered here instead. A tail larger than a page is walked backwards by end time, inclusive of
    /// the oldest millisecond already held and deduplicated by id, so trades sharing that millisecond are not
    /// skipped.
    /// </summary>
    private async Task<IReadOnlyList<IData>> FetchAggTradesAsync(Instrument instrument, RequestTradeTicks request, CancellationToken ct)
    {
        string path = _http.Prefix + "/aggTrades";
        List<(TradeTick Trade, long Id)> trades = new();
        HashSet<long> seen = [];

        if (request.Start is { } start)
        {
            long? fromId = null;
            while (request.Limit is not { } cap || trades.Count < cap)
            {
                int asked = Math.Min(BinanceVenue.TradePage, request.Limit is { } limit ? limit - trades.Count : BinanceVenue.TradePage);
                Dictionary<string, string> query = new()
                {
                    ["symbol"] = BinanceVenue.ToRawSymbol(request.MarketKey),
                    ["limit"] = asked.ToString(CultureInfo.InvariantCulture),
                };
                if (fromId is { } id) { query["fromId"] = id.ToString(CultureInfo.InvariantCulture); }
                else { query["startTime"] = CeilingMilliseconds(start).ToString(CultureInfo.InvariantCulture); }

                using JsonDocument doc = await _http.GetPublicAsync(path, query, BinanceVenue.Weights.Trades, ct).ConfigureAwait(false);
                long lastId = long.MinValue;
                bool beyondEnd = false;
                foreach (JsonElement t in doc.RootElement.EnumerateArray())
                {
                    (TradeTick trade, long tradeId) = ParseTrade(instrument, t);
                    lastId = Math.Max(lastId, tradeId);
                    if (request.End is { } end && trade.EventTime > end) { beyondEnd = true; continue; }
                    if (trade.EventTime < start || !seen.Add(tradeId)) { continue; }
                    trades.Add((trade, tradeId));
                }

                if (beyondEnd || doc.RootElement.GetArrayLength() < asked || lastId == long.MinValue) { break; }
                if (fromId is { } previous && lastId + 1 <= previous) { break; }
                fromId = lastId + 1;
            }

            IEnumerable<TradeTick> ordered = trades.OrderBy(t => t.Trade.EventTime.Value).ThenBy(t => t.Id).Select(t => t.Trade);
            return request.Limit is { } take ? [.. ordered.Take(take).Cast<IData>()] : [.. ordered.Cast<IData>()];
        }

        int wanted = request.Limit ?? BinanceVenue.TradePage;
        long? cursor = request.End?.ToMilliseconds();
        bool firstPage = true;
        while (trades.Count < wanted)
        {
            int asked = firstPage ? Math.Min(BinanceVenue.TradePage, wanted) : BinanceVenue.TradePage;
            firstPage = false;
            Dictionary<string, string> query = new()
            {
                ["symbol"] = BinanceVenue.ToRawSymbol(request.MarketKey),
                ["limit"] = asked.ToString(CultureInfo.InvariantCulture),
            };
            if (cursor is { } ends) { query["endTime"] = ends.ToString(CultureInfo.InvariantCulture); }

            using JsonDocument doc = await _http.GetPublicAsync(path, query, BinanceVenue.Weights.Trades, ct).ConfigureAwait(false);
            long oldestMs = long.MaxValue;
            int added = 0;
            foreach (JsonElement t in doc.RootElement.EnumerateArray())
            {
                (TradeTick trade, long tradeId) = ParseTrade(instrument, t);
                oldestMs = Math.Min(oldestMs, trade.EventTime.ToMilliseconds());
                if (request.End is { } end && trade.EventTime > end) { continue; }
                if (!seen.Add(tradeId)) { continue; }
                trades.Add((trade, tradeId));
                added++;
            }

            if (doc.RootElement.GetArrayLength() < asked || oldestMs == long.MaxValue) { break; }
            if (added == 0)
            {
                throw new InvalidOperationException(
                    "Binance aggregated trades cannot page past the oldest millisecond already held, so the requested limit cannot be served whole.");
            }

            cursor = oldestMs;
        }

        return [.. trades.OrderBy(t => t.Trade.EventTime.Value).ThenBy(t => t.Id).Select(t => t.Trade).TakeLast(wanted).Cast<IData>()];
    }

    /// <summary>
    /// Recent trades with aggregation off. The endpoint accepts no time bounds and keeps only the most recent
    /// page, so the full page is read and the window trimmed from it. A window that starts before that page -
    /// or a limit larger than it - cannot be served by this endpoint at all: answering with the part that
    /// happens to overlap presented a partial history as a whole one, so it is an error instead, and the
    /// aggregated source (the default) is the one that can page to it.
    /// </summary>
    private async Task<IReadOnlyList<IData>> FetchRecentTradesAsync(Instrument instrument, RequestTradeTicks request, CancellationToken ct)
    {
        bool window = request.Start.HasValue || request.End.HasValue;
        Dictionary<string, string> query = new()
        {
            ["symbol"] = BinanceVenue.ToRawSymbol(request.MarketKey),
            ["limit"] = Math.Min(BinanceVenue.TradePage, window ? BinanceVenue.TradePage : request.Limit ?? BinanceVenue.TradePage).ToString(CultureInfo.InvariantCulture),
        };
        using JsonDocument doc = await _http.GetPublicAsync(_http.Prefix + "/trades", query, BinanceVenue.Weights.Trades, ct).ConfigureAwait(false);
        List<IData> trades = new();
        UnixNanos oldest = UnixNanos.MaxValue;
        foreach (JsonElement t in doc.RootElement.EnumerateArray())
        {
            (TradeTick trade, _) = ParseTrade(instrument, t);
            oldest = trade.EventTime < oldest ? trade.EventTime : oldest;
            if ((request.Start.HasValue && trade.EventTime < request.Start.Value) || (request.End.HasValue && trade.EventTime > request.End.Value)) { continue; }
            trades.Add(trade);
        }

        if (doc.RootElement.GetArrayLength() >= BinanceVenue.TradePage
            && ((request.Start is { } start && start < oldest)
                || (request.Start is null && request.Limit is { } limit && limit > doc.RootElement.GetArrayLength())))
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture,
                $"Binance recent trades reach back only to {oldest.ToMilliseconds()} ms, so this request cannot be served whole with UseAggTrades off; enable aggregated trades for older or larger trade history."));
        }

        if (request.Limit is not { } cap) { return trades; }
        return request.Start is null ? [.. trades.TakeLast(cap)] : [.. trades.Take(cap)];
    }
}

/// <summary>
/// Wraps an instrument so it can travel in a <see cref="DataResponse"/>.
/// </summary>
public sealed record InstrumentData(Instrument Instrument) : IData
{
    public MarketKey? MarketKey => Instrument.Id;

    public UnixNanos EventTime => Instrument.EventTime;

    public UnixNanos CreatedTime => Instrument.CreatedTime;
}

public sealed class BinanceDataClientFactory : IDataClientFactory
{
    public string Name => "BINANCE";

    public Type ConfigType => typeof(BinanceDataClientConfig);

    public IDataClient Create(ClientId clientId, DataClientConfig config, TradingRuntimeServices services) =>
        new BinanceDataClient(clientId, (BinanceDataClientConfig)config, services);
}
