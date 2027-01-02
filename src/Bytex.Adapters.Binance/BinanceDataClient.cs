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
    private sealed record DepthUpdate(ulong First, ulong Last, ulong? Previous, OrderBookDeltas? Batch);

    private sealed class DepthStream(int depth)
    {
        public int Depth { get; } = depth;
        public ulong? Sequence { get; set; }
        public bool Bridged { get; set; }
        public bool Recovering { get; set; }
        public List<DepthUpdate> Pending { get; } = [];
    }

    private CancellationTokenSource _bookLifetime = new();

    private readonly object _subscriptions = new();
    private readonly Dictionary<MarketKey, DepthStream> _books = new();
    private readonly HashSet<(MarketKey Id, Type Kind)> _markConsumers = [];
    private readonly HashSet<string> _streams = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CandleSeries> _klineStreams = new(StringComparer.Ordinal);
    private WebSocketClient? _ws;
    private WebSocketClient? _wsMarket;
    // Reserve room for protocol pongs on each market-data connection.
    private const int ControlBurstLimit = 4;
    private const int ControlIntervalMs = 1100;

    private sealed class ControlWindow
    {
        public Queue<long> Sent { get; } = new();
        public Dictionary<string, bool> Pending { get; } = new(StringComparer.Ordinal);
        public Task? Drain { get; set; }
    }

    private readonly Dictionary<bool, ControlWindow> _controls = new();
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
        if (_bookLifetime.IsCancellationRequested)
        {
            _bookLifetime.Dispose();
            _bookLifetime = new CancellationTokenSource();
        }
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

    private WebSocketClient CreateSocket(string url, bool market) => new(new WebSocketClientConfig
    {
        Url = new Uri(url),
        SendWindow = (ControlBurstLimit, TimeSpan.FromMilliseconds(ControlIntervalMs)),
    }, Log)
    {
        OnText = HandleMessageAsync,
        OnConnected = async isReconnect =>
        {
            List<Task> refresh = [];
            lock (_subscriptions)
            {
                _controls.Remove(market); // Rebuild desired state for this connection.
                List<string> streams = _streams.Where(s => IsMarketStream(s) == market).ToList();
                if (!market)
                {
                    foreach (var (id, prior) in _books.ToArray())
                    {
                        var next = new DepthStream(prior.Depth);
                        _books[id] = next;
                        var attempt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        ScheduleRecovery(id, next, attempt);
                        refresh.Add(attempt.Task);
                    }
                }
                if (streams.Count > 0) { SendSubscribe(streams); }
            }

            // Reconnect waits for one bounded snapshot attempt per book. A failed
            // attempt leaves the receiver free to collect updates during retries.
            await Task.WhenAll(refresh).ConfigureAwait(false);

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
        _config.AccountType == BinanceAccountType.UsdMFutures && (stream.Contains("@kline_", StringComparison.Ordinal) || stream.Contains("@markPrice", StringComparison.Ordinal) || stream.Contains("@aggTrade", StringComparison.Ordinal));

    public override async Task DisconnectAsync(CancellationToken ct)
    {
        await StopControlsAsync().ConfigureAwait(false);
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
        StopControlsAsync().GetAwaiter().GetResult();
        _bookLifetime.Dispose();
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
            case SubscribeBars b when b.CandleSeries.IsProvider && b.CandleSeries.Spec.PriceType == PriceType.Last
                && BinanceVenue.IntervalOrNull(b.CandleSeries.Spec) is { } interval:
                {
                    string stream = $"{Lower(b.CandleSeries.MarketKey)}@kline_{interval}";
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
                try
                {
                    await SendBookSnapshotAsync(d.MarketKey, book, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    lock (_subscriptions)
                    {
                        if (_books.TryGetValue(d.MarketKey, out var current) && current == book)
                        {
                            _books.Remove(d.MarketKey);
                            string stream = $"{Lower(d.MarketKey)}@depth@{BinanceVenue.BookStreamInterval}";
                            if (_streams.Remove(stream))
                            {
                                QueueControl(IsMarketStream(stream), [stream], subscribe: false);
                            }
                        }
                    }
                    throw;
                }
                catch
                {
                    lock (_subscriptions) { ScheduleRecovery(d.MarketKey, book); }
                    throw;
                }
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
                UnsubscribeBars b when b.CandleSeries.IsProvider && b.CandleSeries.Spec.PriceType == PriceType.Last
                    && BinanceVenue.IntervalOrNull(b.CandleSeries.Spec) is { } interval =>
                    $"{Lower(b.CandleSeries.MarketKey)}@kline_{interval}",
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
                QueueControl(IsMarketStream(stream), [stream], subscribe: false);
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
            QueueControl(route.Key, route, subscribe: true);
        }
    }

    // Under _subscriptions. Coalesce pending changes to the final desired state
    // of each topic. The socket separately paces writes when its queue backs up.
    private void QueueControl(bool market, IEnumerable<string> streams, bool subscribe)
    {
        WebSocketClient? socket = market ? _wsMarket : _ws;
        if (socket is null || _bookLifetime.IsCancellationRequested) { return; }
        if (!_controls.TryGetValue(market, out var window)) { _controls[market] = window = new(); }
        foreach (var stream in streams) { window.Pending[stream] = subscribe; }
        if (window.Drain is not { IsCompleted: false })
        {
            window.Drain = SendControlsAsync(market, socket, window, _bookLifetime.Token);
        }
    }

    private async Task SendControlsAsync(bool market, WebSocketClient socket, ControlWindow window, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                int delay;
                lock (_subscriptions)
                {
                    if (ct.IsCancellationRequested || _controls.GetValueOrDefault(market) != window) { return; }
                    if (window.Pending.Count == 0) { window.Drain = null; return; }
                    long now = Environment.TickCount64;
                    while (window.Sent.TryPeek(out long oldest) && now - oldest >= ControlIntervalMs) { window.Sent.Dequeue(); }
                    if (window.Sent.Count < ControlBurstLimit)
                    {
                        bool subscribe = window.Pending.First().Value;
                        var topics = window.Pending.Where(x => x.Value == subscribe).Select(x => x.Key).Take(100).ToArray();
                        socket.SendText(JsonSerializer.Serialize(new
                        {
                            method = subscribe ? "SUBSCRIBE" : "UNSUBSCRIBE",
                            @params = topics, id = Interlocked.Increment(ref _requestId),
                        }));
                        foreach (var topic in topics) { window.Pending.Remove(topic); }
                        window.Sent.Enqueue(Environment.TickCount64);
                        continue;
                    }
                    delay = (int)(ControlIntervalMs - (now - window.Sent.Peek()));
                }
                await Task.Delay(delay, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { Log.LogWarning(e, "Binance control send failed. Desired subscriptions retained for reconnect"); }
    }

    private Task StopControlsAsync()
    {
        lock (_subscriptions)
        {
            _bookLifetime.Cancel();
            var drains = _controls.Values.Select(window => window.Drain).OfType<Task>().ToArray();
            _controls.Clear();
            return Task.WhenAll(drains);
        }
    }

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
        var bid = instrument.MakePrice(d.Dec("b"));
        var ask = instrument.MakePrice(d.Dec("a"));
        var bidSize = instrument.MakeQuantity(d.Dec("B"));
        var askSize = instrument.MakeQuantity(d.Dec("A"));
        if (bid.Value <= 0 || ask.Value <= 0 || bidSize.Value <= 0 || askSize.Value <= 0) { return; }
        HandleData(new QuoteTick(instrument.Id, bid, ask, bidSize, askSize, eventTime, now));
    }

    private void HandleTrade(JsonElement d)
    {
        Instrument? instrument = InstrumentFor(d.Str("s"));
        if (instrument is null)
        {
            return;
        }

        bool buyerIsMaker = d.Bool("m");
        var price = instrument.MakePrice(d.Dec("p"));
        var size = instrument.MakeQuantity(d.Dec("q"));
        if (price.Value <= 0 || size.Value <= 0) { return; }
        HandleData(new TradeTick(instrument.Id, price, size,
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

        var update = new DepthUpdate((ulong)d.Long("U"), sequence, d.Has("pu") ? (ulong)d.Long("pu") : null,
            deltas.Count == 0 ? null : new OrderBookDeltas(instrument.Id, deltas, RecordFlags.Last, sequence, eventTime, Clock.Timestamp));
        lock (_subscriptions)
        {
            if (!_books.TryGetValue(instrument.Id, out var book)) { return; }
            if (book.Sequence.HasValue && ApplyContiguous(book, update)) { return; }
            bool gap = book.Sequence.HasValue;
            book.Sequence = null;
            // A pending book already has a seed request. Its result checks the retained sequence before replay.
            if (book.Pending.Count == 4096) { book.Pending.Clear(); }
            book.Pending.Add(update);
            if (gap) { ScheduleRecovery(instrument.Id, book); }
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
        if (decimal.TryParse(d.StrOpt("p"), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal mark)
            && instrument.MakePrice(mark) is { Value: > 0 } markPrice)
        {
            HandleData(new MarkPriceUpdate(instrument.Id, markPrice, eventTime, now));
        }
        if (decimal.TryParse(d.StrOpt("i"), NumberStyles.Float, CultureInfo.InvariantCulture, out decimal index)
            && instrument.MakePrice(index) is { Value: > 0 } indexPrice)
        {
            HandleData(new IndexPriceUpdate(instrument.Id, indexPrice, eventTime, now));
        }

        if (instrument.InstrumentClass == InstrumentClass.Swap && d.Has("r") && d.Has("T") && d.Long("T") > 0)
        {
            HandleData(new FundingRateUpdate(instrument.Id, d.Dec("r"), d.Has("T") ? d.Ms("T") : null, eventTime, now));
        }
    }

    private bool ApplyContiguous(DepthStream book, DepthUpdate update)
    {
        ulong sequence = book.Sequence!.Value;
        bool futures = BinanceVenue.IsFutures(_config.AccountType);
        if (update.Last < sequence || (update.Last == sequence && (!futures || book.Bridged))) { return true; }
        if (!IsContiguous(sequence, book.Bridged, futures, update)) { return false; }
        book.Bridged = true;
        book.Sequence = update.Last;
        if (update.Last > sequence && update.Batch is { } batch) { HandleData(batch); }
        return true;
    }

    private static bool IsContiguous(ulong sequence, bool bridged, bool futures, DepthUpdate update) =>
        futures ? (bridged ? update.Previous == sequence : update.First <= sequence && update.Last >= sequence)
            : update.First <= sequence + 1 && update.Last >= sequence + 1;

    // Called with _subscriptions held. A newer subscription or socket invalidates this generation.
    private void ScheduleRecovery(MarketKey id, DepthStream book, TaskCompletionSource? firstAttempt = null)
    {
        if (book.Recovering || _bookLifetime.IsCancellationRequested)
        {
            firstAttempt?.TrySetResult();
            return;
        }
        book.Recovering = true;
        _ = RecoverAsync(id, book, _bookLifetime.Token, firstAttempt);
    }

    private async Task RecoverAsync(MarketKey id, DepthStream book, CancellationToken ct, TaskCompletionSource? firstAttempt)
    {
        await Task.Yield();
        int delayMs = 250;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                lock (_subscriptions)
                {
                    if (!_books.TryGetValue(id, out var current) || current != book) { return; }
                }
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(10));
                    await SendBookSnapshotAsync(id, book, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    Log.LogWarning(e, "Binance book {Market} is waiting for a fresh snapshot", id);
                }
                lock (_subscriptions)
                {
                    if (book.Sequence.HasValue) { book.Recovering = false; return; }
                }
                firstAttempt?.TrySetResult();
                firstAttempt = null;
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
                delayMs = Math.Min(5000, delayMs * 2);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            firstAttempt?.TrySetResult();
        }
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
        int weight = BinanceVenue.IsFutures(_config.AccountType)
            ? depth switch { <= 50 => 2, <= 100 => 5, <= 500 => 10, _ => 20 }
            : depth switch { <= 100 => 5, <= 500 => 25, _ => 50 };
        using JsonDocument doc = await _http.GetPublicAsync(_http.Prefix + "/depth", query, weight, ct).ConfigureAwait(false);
        JsonElement root = doc.RootElement;
        ulong sequence = (ulong)root.Long("lastUpdateId");
        UnixNanos now = Clock.Timestamp;
        List<OrderBookDelta> deltas = [OrderBookDelta.Clear(marketKey, sequence, now, now)];
        ulong orderId = 0;
        foreach (JsonElement level in root.GetProperty("bids").EnumerateArray())
        {
            if (instrument.MakePrice(level[0].DecValue()).Value <= 0 || instrument.MakeQuantity(level[1].DecValue()).Value <= 0) { continue; }
            deltas.Add(new OrderBookDelta(marketKey, BookAction.Add, new BookOrder(OrderSide.Buy, instrument.MakePrice(level[0].DecValue()), instrument.MakeQuantity(level[1].DecValue()), ++orderId), RecordFlags.None, sequence, now, now));
        }

        foreach (JsonElement level in root.GetProperty("asks").EnumerateArray())
        {
            if (instrument.MakePrice(level[0].DecValue()).Value <= 0 || instrument.MakeQuantity(level[1].DecValue()).Value <= 0) { continue; }
            deltas.Add(new OrderBookDelta(marketKey, BookAction.Add, new BookOrder(OrderSide.Sell, instrument.MakePrice(level[0].DecValue()), instrument.MakeQuantity(level[1].DecValue()), ++orderId), RecordFlags.None, sequence, now, now));
        }

        lock (_subscriptions)
        {
            if (!_books.TryGetValue(marketKey, out var active) || active != book || ct.IsCancellationRequested) { return; }
            bool futures = BinanceVenue.IsFutures(_config.AccountType);
            book.Pending.RemoveAll(update => futures ? update.Last < sequence : update.Last <= sequence);
            if (book.Pending.Count > 0 && !IsContiguous(sequence, false, futures, book.Pending[0]))
            {
                book.Sequence = null;
                ScheduleRecovery(marketKey, book);
                return;
            }
            book.Sequence = sequence;
            book.Bridged = false;
            HandleData(new OrderBookDeltas(marketKey, deltas, RecordFlags.Snapshot | RecordFlags.Last, sequence, now, now));
            int applied = 0;
            foreach (var queued in book.Pending)
            {
                if (!ApplyContiguous(book, queued)) { break; }
                applied++;
            }
            book.Pending.RemoveRange(0, applied);
            if (book.Pending.Count > 0)
            {
                book.Sequence = null;
                ScheduleRecovery(marketKey, book);
            }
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
                    var inst = _instruments.Find(ri.MarketKey);
                    if (inst is not null) { HandleInstrument(inst); }
                    SendResponse(ri, typeof(Instrument), inst is not null ? [new InstrumentData(inst)] : []);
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
        // Recent trades do not accept time bounds. Read their full page before trimming.
        bool recentWindow = !_config.UseAggTrades && (request.Start.HasValue || request.End.HasValue);
        string path = _http.Prefix + (_config.UseAggTrades ? "/aggTrades" : "/trades");
        int page = Math.Min(BinanceVenue.TradePage, recentWindow ? BinanceVenue.TradePage : request.Limit ?? BinanceVenue.TradePage);
        Dictionary<string, string> query = new()
        {
            ["symbol"] = BinanceVenue.ToRawSymbol(request.MarketKey),
            ["limit"] = page.ToString(CultureInfo.InvariantCulture),
        };
        if (_config.UseAggTrades)
        {
            if (request.Start is { } s)
            {
                query["startTime"] = CeilingMilliseconds(s).ToString(CultureInfo.InvariantCulture);
            }

            if (request.End is { } e)
            {
                query["endTime"] = e.ToMilliseconds().ToString(CultureInfo.InvariantCulture);
            }
        }

        List<IData> trades = new();
        if (_config.UseAggTrades && BinanceVenue.IsFutures(_config.AccountType) && request.Start is { } first && request.End is { } last)
        {
            // The futures families refuse a start and end an hour or more apart, so a longer window is walked in
            // spans they accept. A full page ends the walk: going on from the next span would leave a gap.
            long end = last.ToMilliseconds();
            for (long from = CeilingMilliseconds(first); from <= end; from += BinanceVenue.FuturesTradeWindowMs)
            {
                query["startTime"] = from.ToString(CultureInfo.InvariantCulture);
                query["endTime"] = Math.Min(end, from + BinanceVenue.FuturesTradeWindowMs - 1).ToString(CultureInfo.InvariantCulture);
                if (await ReadTradesAsync(path, query, request, instrument, trades, ct).ConfigureAwait(false) >= page || trades.Count >= page)
                {
                    break;
                }
            }
        }
        else
        {
            await ReadTradesAsync(path, query, request, instrument, trades, ct).ConfigureAwait(false);
        }

        if (request.Limit is not { } cap) { return trades; }
        return request.Start is null ? [.. trades.TakeLast(cap)] : [.. trades.Take(cap)];
    }

    /// <summary>Adds the trades of one answer that belong to the request, and returns how many rows the venue sent.</summary>
    private async Task<int> ReadTradesAsync(
        string path, Dictionary<string, string> query, RequestTradeTicks request, Instrument instrument, List<IData> trades, CancellationToken ct)
    {
        using JsonDocument doc = await _http.GetPublicAsync(path, query, BinanceVenue.Weights.Trades, ct).ConfigureAwait(false);
        foreach (JsonElement t in doc.RootElement.EnumerateArray())
        {
            bool buyerIsMaker = t.Bool("m") || t.Bool("isBuyerMaker");
            string id = t.Has("a") ? t.Long("a").ToString(CultureInfo.InvariantCulture) : t.Long("id").ToString(CultureInfo.InvariantCulture);
            UnixNanos ts = t.Has("T") ? t.Ms("T") : t.Ms("time");
            if ((request.Start.HasValue && ts < request.Start.Value) || (request.End.HasValue && ts > request.End.Value)) { continue; }
            var price = instrument.MakePrice(t.Has("p") ? t.Dec("p") : t.Dec("price"));
            var size = instrument.MakeQuantity(t.Has("q") ? t.Dec("q") : t.Dec("qty"));
            if (price.Value <= 0 || size.Value <= 0) { continue; }
            trades.Add(new TradeTick(instrument.Id, price, size,
                buyerIsMaker ? AggressorSide.Seller : AggressorSide.Buyer, new TradeId(id), ts, ts));
        }

        return doc.RootElement.GetArrayLength();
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
