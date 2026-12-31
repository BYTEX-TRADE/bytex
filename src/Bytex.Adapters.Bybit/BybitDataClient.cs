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

namespace Bytex.Adapters.Bybit;

/// <summary>
/// Market data from Bybit V5 public streams and REST history.
/// </summary>
public sealed class BybitDataClient : DataClientBase
{
    private readonly BybitDataClientConfig _config;
    private readonly BybitHttp _http;
    private readonly BybitInstrumentProvider _instruments;
    private readonly object _subscriptions = new();
    private readonly HashSet<(MarketKey Id, Type Kind)> _tickerConsumers = [];
    private readonly HashSet<string> _topics = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CandleSeries> _klineTopics = new(StringComparer.Ordinal);
    private readonly Dictionary<MarketKey, UnixNanos> _nextFunding = new();
    private readonly Dictionary<MarketKey, (decimal Bid, decimal Ask, decimal BidSize, decimal AskSize)> _bookTops = new();

    /// <summary>
    /// The options whose trades are subscribed. Kept because one option trade topic serves every contract on an
    /// underlying, so dropping it when a single contract unsubscribes would stop the trades of all the others.
    /// </summary>
    private readonly HashSet<MarketKey> _optionTradeSubscribers = new();
    private WebSocketClient? _ws;

    public BybitDataClient(ClientId clientId, BybitDataClientConfig config, TradingRuntimeServices services)
        : base(clientId, BybitVenue.Venue, services)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _http = new BybitHttp(config, Log);
        _instruments = new BybitInstrumentProvider(_http, config.ProductType, config.InstrumentProvider, Log);
    }

    public BybitInstrumentProvider Instruments => _instruments;

    public override async Task ConnectAsync(CancellationToken ct)
    {
        await _instruments.InitializeAsync(ct).ConfigureAwait(false);
        foreach (Instrument instrument in _instruments.GetAll())
        {
            HandleInstrument(instrument);
        }

        _ws = new WebSocketClient(new WebSocketClientConfig { Url = new Uri(BybitVenue.WsPublic(_config)), PingMessage = "{\"op\":\"ping\"}", PingInterval = BybitVenue.PingInterval }, Log)
        {
            OnText = HandleMessageAsync,
            OnConnected = isReconnect =>
            {
                lock (_subscriptions)
                {
                    _bookTops.Clear();
                    _nextFunding.Clear();
                    foreach (string[] group in _topics.Chunk(10))
                    {
                        Send(new { op = "subscribe", args = group });
                    }
                }

                // The drop marked the client disconnected and the socket reconnects by itself: say so, or the mark stays for good while data flows.
                if (isReconnect)
                {
                    NotifyConnected();
                }

                return Task.CompletedTask;
            },
            OnDisconnected = reason =>
            {
                lock (_subscriptions)
                {
                    _bookTops.Clear();
                    _nextFunding.Clear();
                }

                NotifyDisconnected(reason);
                return Task.CompletedTask;
            },
        };
        await _ws.ConnectAsync(ct).ConfigureAwait(false);
        NotifyConnected();
    }

    public override async Task DisconnectAsync(CancellationToken ct)
    {
        if (_ws is not null)
        {
            await _ws.DisposeAsync().ConfigureAwait(false);
            _ws = null;
        }

        lock (_subscriptions)
        {
            _bookTops.Clear();
            _nextFunding.Clear();
        }

        NotifyDisconnected("disconnect requested");
    }

    protected override void OnDispose()
    {
        _ws?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _http.Dispose();
    }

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
                // Options take their top of book from the tickers topic, because this venue's orderbook.1 topic
                // does not serve them: measured, the option socket accepts orderbook.1, lists it under
                // successTopics and delivers nothing for it, while tickers carries bid, ask and both sizes.
                if (_config.ProductType == BybitProductType.Option) { AddTicker(q.MarketKey, command.GetType()); }
                else { AddTopic($"orderbook.{BybitVenue.TopOfBookDepth}.{Raw(q.MarketKey)}"); }
                break;
            case SubscribeTradeTicks t when _config.ProductType == BybitProductType.Option:
                {
                    // The option socket publishes trades PER UNDERLYING and not per contract: publicTrade.BTC
                    // delivers every BTC option's trades, each row naming its own contract, while
                    // publicTrade.<contract> is accepted, reported as a success and silent. So the subscription
                    // names the underlying, which has to be known - it comes from the instrument and not from the
                    // symbol's spelling.
                    if (Underlying(t.MarketKey) is not { } coin)
                    {
                        Sink.OnSubscriptionFailed(
                            ClientId,
                            command,
                            $"{t.MarketKey} is not loaded, so the underlying Bybit publishes its option trades under is unknown");
                        return;
                    }

                    lock (_subscriptions)
                    {
                        _optionTradeSubscribers.Add(t.MarketKey);
                        AddTopic($"publicTrade.{coin}");
                    }

                    break;
                }

            case SubscribeTradeTicks t:
                AddTopic($"publicTrade.{Raw(t.MarketKey)}");
                break;
            case SubscribeBars b when b.CandleSeries.IsProvider && b.CandleSeries.Spec.PriceType == PriceType.Last
                && BybitVenue.HasCandles(_config.ProductType)
                && BybitVenue.IntervalOrNull(b.CandleSeries.Spec) is { } interval:
                {
                    string topic = $"kline.{interval}.{Raw(b.CandleSeries.MarketKey)}";
                    lock (_subscriptions)
                    {
                        _klineTopics[topic] = b.CandleSeries;
                        AddTopic(topic);
                    }
                    break;
                }

            case SubscribeOrderBookDeltas d:
                if (BookDepth(d.Depth) is { } depth)
                {
                    AddTopic($"orderbook.{depth}.{Raw(d.MarketKey)}");
                }
                else
                {
                    Sink.OnSubscriptionFailed(ClientId, command, $"Bybit {_config.ProductType} cannot serve book depth {d.Depth}.");
                }
                break;
            case SubscribeMarkPrices when _config.ProductType != BybitProductType.Spot:
            case SubscribeIndexPrices when _config.ProductType != BybitProductType.Spot:
                AddTicker(InstrumentOf(command), command.GetType());
                break;
            case SubscribeFundingRates when BybitVenue.PaysFunding(_config.ProductType):
                AddTicker(InstrumentOf(command), command.GetType());
                break;
            default:
                Sink.OnSubscriptionFailed(ClientId, command, $"{command.GetType().Name} is not supported by the Bybit {_config.ProductType} data client");
                break;
        }
    }

    // A depth of zero requests the full published book. Never round a request down.
    private int[] Depths => _config.ProductType == BybitProductType.Option
        ? [BybitVenue.SmallOptionBookDepth, BybitVenue.LargeOptionBookDepth]
        : [BybitVenue.SmallBookDepth, BybitVenue.LargeBookDepth, 1000];

    private int? BookDepth(int requested)
    {
        int[] depths = Depths;
        if (requested == 0) { return depths[^1]; }
        if (requested < 0) { return null; }
        foreach (var depth in depths)
        {
            if (depth >= requested) { return depth; }
        }
        return null;
    }

    /// <summary>
    /// The coin an option is written on, as the instrument states it - never read off the symbol. Null when this
    /// client holds no such instrument, which is a question it cannot answer rather than one to guess at.
    /// </summary>
    private string? Underlying(MarketKey id) =>
        (_instruments.Find(id) ?? Services.Cache.Instrument(id))?.BaseCurrency?.Code;

    private static MarketKey InstrumentOf(SubscribeCommand command) => command switch
    {
        SubscribeMarkPrices m => m.MarketKey,
        SubscribeIndexPrices i => i.MarketKey,
        SubscribeFundingRates f => f.MarketKey,
        _ => throw new ArgumentOutOfRangeException(nameof(command)),
    };

    private void AddTicker(MarketKey id, Type kind)
    {
        lock (_subscriptions)
        {
            _tickerConsumers.Add((id, kind));
            AddTopic($"tickers.{Raw(id)}");
        }
    }

    private string? ReleaseTicker(MarketKey id, Type kind) =>
        _tickerConsumers.Remove((id, kind)) && !_tickerConsumers.Any(x => x.Id == id) ? $"tickers.{Raw(id)}" : null;

    public override Task UnsubscribeAsync(UnsubscribeCommand command, CancellationToken ct)
    {
        lock (_subscriptions)
        {
            return RemoveSubscription(command);
        }
    }

    private Task RemoveSubscription(UnsubscribeCommand command)
    {
        if (command is UnsubscribeOrderBookDeltas book)
        {
            foreach (var depth in Depths) { RemoveTopic($"orderbook.{depth}.{Raw(book.MarketKey)}"); }
            return Task.CompletedTask;
        }

        if (command is UnsubscribeTradeTicks ut && _config.ProductType == BybitProductType.Option)
        {
            return UnsubscribeOptionTradesAsync(ut);
        }

        if (command is UnsubscribeQuoteTicks quotes) { _bookTops.Remove(quotes.MarketKey); }
        if (command is UnsubscribeFundingRates funding) { _nextFunding.Remove(funding.MarketKey); }

        string? topic = command switch
        {
            UnsubscribeQuoteTicks q => _config.ProductType == BybitProductType.Option
                ? ReleaseTicker(q.MarketKey, typeof(SubscribeQuoteTicks))
                : $"orderbook.{BybitVenue.TopOfBookDepth}.{Raw(q.MarketKey)}",
            UnsubscribeTradeTicks t => $"publicTrade.{Raw(t.MarketKey)}",
            UnsubscribeBars b when b.CandleSeries.IsProvider && b.CandleSeries.Spec.PriceType == PriceType.Last
                && BybitVenue.IntervalOrNull(b.CandleSeries.Spec) is { } interval =>
                $"kline.{interval}.{Raw(b.CandleSeries.MarketKey)}",
            UnsubscribeMarkPrices m => ReleaseTicker(m.MarketKey, typeof(SubscribeMarkPrices)),
            UnsubscribeIndexPrices i => ReleaseTicker(i.MarketKey, typeof(SubscribeIndexPrices)),
            UnsubscribeFundingRates f => ReleaseTicker(f.MarketKey, typeof(SubscribeFundingRates)),
            _ => null,
        };

        if (topic is not null && RemoveTopic(topic))
        {
            if (command is UnsubscribeQuoteTicks q && _config.ProductType != BybitProductType.Option)
            {
                _bookTops.Remove(q.MarketKey);
            }
            else if (topic.StartsWith("tickers.", StringComparison.Ordinal))
            {
                MarketKey? id = command switch
                {
                    UnsubscribeQuoteTicks uq => uq.MarketKey,
                    UnsubscribeMarkPrices um => um.MarketKey,
                    UnsubscribeIndexPrices ui => ui.MarketKey,
                    UnsubscribeFundingRates uf => uf.MarketKey,
                    _ => null,
                };
                if (id is { } key)
                {
                    _bookTops.Remove(key);
                    _nextFunding.Remove(key);
                }
            }
        }

        return Task.CompletedTask;
    }

    private bool RemoveTopic(string topic)
    {
        if (_topics.Remove(topic))
        {
            _klineTopics.Remove(topic);
            Send(new { op = "unsubscribe", args = new[] { topic } });
            return true;
        }

        return false;
    }

    /// <summary>
    /// Drops one option's trades, and the shared topic only when it was the last contract using it. This venue
    /// publishes option trades per underlying, so the naive unsubscribe would have taken away the trades of every
    /// other contract on the same coin - silently, while each of those subscriptions still looked alive.
    /// </summary>
    private Task UnsubscribeOptionTradesAsync(UnsubscribeTradeTicks command)
    {
        if (!_optionTradeSubscribers.Remove(command.MarketKey) || Underlying(command.MarketKey) is not { } coin)
        {
            return Task.CompletedTask;
        }

        if (_optionTradeSubscribers.Any(id => Underlying(id) == coin))
        {
            return Task.CompletedTask;
        }

        string topic = $"publicTrade.{coin}";
        if (_topics.Remove(topic))
        {
            Send(new { op = "unsubscribe", args = new[] { topic } });
        }

        return Task.CompletedTask;
    }

    private void AddTopic(string topic)
    {
        lock (_subscriptions)
        {
            if (_topics.Add(topic))
            {
                Send(new { op = "subscribe", args = new[] { topic } });
            }
        }
    }

    private void Send(object message) => _ws?.SendText(JsonSerializer.Serialize(message));

    private static string Raw(MarketKey id) => BybitVenue.ToRawSymbol(id);

    private Instrument? InstrumentFor(string rawSymbol)
    {
        MarketKey id = BybitVenue.ToMarketKey(rawSymbol, _config.ProductType);
        return _instruments.Find(id) ?? Services.Cache.Instrument(id);
    }

    private Task HandleMessageAsync(string text)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("topic", out JsonElement topicElement))
            {
                return Task.CompletedTask;
            }

            string topic = topicElement.GetString() ?? string.Empty;
            JsonElement data = root.GetProperty("data");
            UnixNanos ts = root.Has("ts") ? root.Ms("ts") : Clock.Timestamp;
            string type = root.Str("type");

            if (topic.StartsWith($"orderbook.{BybitVenue.TopOfBookDepth}.", StringComparison.Ordinal))
            {
                lock (_subscriptions) { HandleTopOfBook(data, ts, type == "snapshot"); }
            }
            else if (topic.StartsWith("orderbook.", StringComparison.Ordinal))
            {
                HandleBook(data, ts, type == "snapshot");
            }
            else if (topic.StartsWith("publicTrade.", StringComparison.Ordinal))
            {
                HandleTrades(data);
            }
            else if (topic.StartsWith("kline.", StringComparison.Ordinal))
            {
                HandleKline(topic, data);
            }
            else if (topic.StartsWith("tickers.", StringComparison.Ordinal))
            {
                lock (_subscriptions) { HandleTicker(data, ts, type == "snapshot"); }
            }
        }
        catch (Exception e)
        {
            Log.LogWarning(e, "Failed to parse Bybit message: {Text}", LogText.Truncate(text, LogText.MaxMessageLength));
        }

        return Task.CompletedTask;
    }

    private void HandleTopOfBook(JsonElement d, UnixNanos ts, bool snapshot)
    {
        Instrument? instrument = InstrumentFor(d.Str("s"));
        if (instrument is null)
        {
            return;
        }

        decimal bid, ask, bidSize, askSize;
        lock (_subscriptions)
        {
            (bid, ask, bidSize, askSize) = snapshot ? default : _bookTops.GetValueOrDefault(instrument.Id);
            foreach (JsonElement level in d.GetProperty("b").EnumerateArray())
            {
                decimal size = level[1].DecValue();
                if (size > 0m) { (bid, bidSize) = (level[0].DecValue(), size); }
                else if (bid == level[0].DecValue()) { (bid, bidSize) = (0m, 0m); }
            }
            foreach (JsonElement level in d.GetProperty("a").EnumerateArray())
            {
                decimal size = level[1].DecValue();
                if (size > 0m) { (ask, askSize) = (level[0].DecValue(), size); }
                else if (ask == level[0].DecValue()) { (ask, askSize) = (0m, 0m); }
            }
            _bookTops[instrument.Id] = (bid, ask, bidSize, askSize);
        }
        if (bid <= 0m || ask <= 0m) { return; }
        HandleData(new QuoteTick(instrument.Id, instrument.MakePrice(bid), instrument.MakePrice(ask), instrument.MakeQuantity(bidSize), instrument.MakeQuantity(askSize), ts, Clock.Timestamp));
    }

    private void HandleBook(JsonElement d, UnixNanos ts, bool snapshot)
    {
        Instrument? instrument = InstrumentFor(d.Str("s"));
        if (instrument is null)
        {
            return;
        }

        ulong sequence = (ulong)d.Long("seq");
        UnixNanos now = Clock.Timestamp;
        List<OrderBookDelta> deltas = new();
        if (snapshot)
        {
            deltas.Add(OrderBookDelta.Clear(instrument.Id, sequence, ts, now));
        }

        ulong orderId = 0;
        foreach (JsonElement level in d.GetProperty("b").EnumerateArray())
        {
            decimal size = level[1].DecValue();
            if (size < 0m || (snapshot && size == 0m)) { continue; }
            deltas.Add(new OrderBookDelta(instrument.Id, size == 0m ? BookAction.Delete : snapshot ? BookAction.Add : BookAction.Update,
                new BookOrder(OrderSide.Buy, instrument.MakePrice(level[0].DecValue()), instrument.MakeQuantity(size), ++orderId), RecordFlags.None, sequence, ts, now));
        }

        foreach (JsonElement level in d.GetProperty("a").EnumerateArray())
        {
            decimal size = level[1].DecValue();
            if (size < 0m || (snapshot && size == 0m)) { continue; }
            deltas.Add(new OrderBookDelta(instrument.Id, size == 0m ? BookAction.Delete : snapshot ? BookAction.Add : BookAction.Update,
                new BookOrder(OrderSide.Sell, instrument.MakePrice(level[0].DecValue()), instrument.MakeQuantity(size), ++orderId), RecordFlags.None, sequence, ts, now));
        }

        if (deltas.Count == 0) { return; }
        HandleData(new OrderBookDeltas(instrument.Id, deltas, snapshot ? RecordFlags.Snapshot | RecordFlags.Last : RecordFlags.Last, sequence, ts, now));
    }

    private void HandleTrades(JsonElement data)
    {
        foreach (JsonElement t in data.EnumerateArray())
        {
            Instrument? instrument = InstrumentFor(t.Str("s"));
            if (instrument is null)
            {
                continue;
            }

            if (t.Dec("p") <= 0m || t.Dec("v") <= 0m) { continue; }
            var price = instrument.MakePrice(t.Dec("p"));
            var size = instrument.MakeQuantity(t.Dec("v"));
            if (price.Value <= 0m || size.Value <= 0m) { continue; }
            HandleData(new TradeTick(instrument.Id, price, size,
                t.Str("S") == "Buy" ? AggressorSide.Buyer : AggressorSide.Seller, new TradeId(t.Str("i")), t.Ms("T"), Clock.Timestamp));
        }
    }

    private void HandleKline(string topic, JsonElement data)
    {
        CandleSeries candleSeries;
        lock (_subscriptions)
        {
            if (!_klineTopics.TryGetValue(topic, out candleSeries)) { return; }
        }

        Instrument? instrument = _instruments.Find(candleSeries.MarketKey) ?? Services.Cache.Instrument(candleSeries.MarketKey);
        if (instrument is null)
        {
            return;
        }

        foreach (JsonElement k in data.EnumerateArray())
        {
            bool confirmed = k.Bool("confirm");
            if (!confirmed && !_config.HandleRevisedBars)
            {
                continue;
            }

            HandleData(new Bar(candleSeries, instrument.MakePrice(k.Dec("open")), instrument.MakePrice(k.Dec("high")), instrument.MakePrice(k.Dec("low")), instrument.MakePrice(k.Dec("close")),
                instrument.MakeQuantity(k.Dec("volume")), UnixNanos.FromMilliseconds(k.Long("end") + 1), Clock.Timestamp, IsRevision: !confirmed));
        }
    }

    private void HandleTicker(JsonElement d, UnixNanos ts, bool snapshot)
    {
        Instrument? instrument = InstrumentFor(d.Str("symbol"));
        if (instrument is null)
        {
            return;
        }

        UnixNanos now = Clock.Timestamp;
        if (_config.ProductType == BybitProductType.Option)
        {
            HandleOptionTopOfBook(instrument, d, ts, now, snapshot);
        }

        // An option's premium tick cannot express the underlying or an indicative premium below one tick.
        Price ReferencePrice(decimal value) => _config.ProductType == BybitProductType.Option
            ? Price.FromDecimal(value) : instrument.MakePrice(value);

        if (d.Dec("markPrice") is > 0m and var mark && ReferencePrice(mark) is { Value: > 0m } markPrice)
        {
            HandleData(new MarkPriceUpdate(instrument.Id, markPrice, ts, now));
        }

        if (d.Dec("indexPrice") is > 0m and var index && ReferencePrice(index) is { Value: > 0m } indexPrice)
        {
            HandleData(new IndexPriceUpdate(instrument.Id, indexPrice, ts, now));
        }

        if (instrument.InstrumentClass != InstrumentClass.Swap) { return; }
        UnixNanos? nextFunding = null;
        lock (_subscriptions)
        {
            if (snapshot || d.Has("nextFundingTime")) { _nextFunding.Remove(instrument.Id); }
            if (d.Long("nextFundingTime") > 0) { _nextFunding[instrument.Id] = d.Ms("nextFundingTime"); }
            if (_nextFunding.TryGetValue(instrument.Id, out var next)) { nextFunding = next; }
        }
        if (d.Has("fundingRate") && d.Str("fundingRate").Length > 0)
        {
            HandleData(new FundingRateUpdate(instrument.Id, d.Dec("fundingRate"), nextFunding, ts, now));
        }
    }

    /// <summary>
    /// An option's top of book, which arrives on the tickers topic because this venue's orderbook.1 topic does not
    /// serve options at all.
    /// <para>
    /// The field names are the option market's own - bidPrice and bidSize where the contract markets write
    /// bid1Price and bid1Size - and a delta carries only what changed, so the side that did not change is carried
    /// forward from the last one. A quote needs both sides, and a book with no bid or no ask is not a quote: these
    /// contracts are illiquid enough that one-sided books are ordinary rather than exceptional.
    /// </para>
    /// </summary>
    private void HandleOptionTopOfBook(Instrument instrument, JsonElement d, UnixNanos ts, UnixNanos now, bool snapshot)
    {
        decimal bid, ask, bidSize, askSize;
        lock (_subscriptions)
        {
            if (snapshot) { _bookTops.Remove(instrument.Id); }
            (bid, ask, bidSize, askSize) = _bookTops.GetValueOrDefault(instrument.Id);
            if (d.Has("bidPrice")) { bid = d.Dec("bidPrice"); }
            if (d.Has("askPrice")) { ask = d.Dec("askPrice"); }
            if (d.Has("bidSize")) { bidSize = d.Dec("bidSize"); }
            if (d.Has("askSize")) { askSize = d.Dec("askSize"); }
            _bookTops[instrument.Id] = (bid, ask, bidSize, askSize);
        }
        if (bid <= 0m || ask <= 0m)
        {
            return;
        }

        HandleData(new QuoteTick(
            instrument.Id,
            instrument.MakePrice(bid),
            instrument.MakePrice(ask),
            instrument.MakeQuantity(bidSize),
            instrument.MakeQuantity(askSize),
            ts,
            now));
    }

    // ----- Historical requests -----

    public override async Task RequestAsync(RequestCommand command, CancellationToken ct)
    {
        try
        {
            switch (command)
            {
                case RequestBars rb:
                    SendResponse(rb, typeof(Bar), await FetchBarsAsync(rb, ct).ConfigureAwait(false));
                    break;
                case RequestTradeTicks rt:
                    SendResponse(rt, typeof(TradeTick), await FetchTradesAsync(rt, ct).ConfigureAwait(false));
                    break;
                case RequestFundingRates rf:
                    SendResponse(rf, typeof(FundingRateUpdate), await FetchFundingRatesAsync(rf, ct).ConfigureAwait(false));
                    break;
                case RequestInstrument ri:
                    await _instruments.LoadAsync(ri.MarketKey, ct).ConfigureAwait(false);
                    if (_instruments.Find(ri.MarketKey) is { } inst)
                    {
                        HandleInstrument(inst);
                    }

                    SendResponse(ri, typeof(Instrument), []);
                    break;
                default:
                    SendErrorResponse(command, $"{command.GetType().Name} is not supported by the Bybit data client");
                    break;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.LogError(e, "Bybit request {Request} failed", command.GetType().Name);
            SendErrorResponse(command, e.Message);
        }
    }

    /// <summary>
    /// The candle history the venue holds. The paging and the newest-first reversal live in
    /// <see cref="BybitHistory"/>, which a catalog download calls as well, so stored bars and a node's bars come from
    /// one piece of code rather than two that agree until the venue changes a default.
    /// </summary>
    private async Task<IReadOnlyList<IData>> FetchBarsAsync(RequestBars request, CancellationToken ct)
    {
        Instrument instrument = RequireLoaded(_instruments.Find(request.CandleSeries.MarketKey) ?? Services.Cache.Instrument(request.CandleSeries.MarketKey), request.CandleSeries.MarketKey);

        return [.. await BybitHistory.FetchBarsAsync(_http, instrument, request.CandleSeries, request.Start, request.End, request.Limit, Clock.Timestamp, ct).ConfigureAwait(false)];
    }

    /// <summary>
    /// The funding a perpetual has charged. The paging and the newest-first reversal live in
    /// <see cref="BybitHistory"/>, which a catalog download calls as well, so stored rates and a node's rates come
    /// from one piece of code.
    /// </summary>
    private async Task<IReadOnlyList<IData>> FetchFundingRatesAsync(RequestFundingRates request, CancellationToken ct)
    {
        RequireLoaded(_instruments.Find(request.MarketKey) ?? Services.Cache.Instrument(request.MarketKey), request.MarketKey);

        IReadOnlyList<FundingRateUpdate> rates = await BybitHistory.FetchFundingRatesAsync(
            _http,
            request.MarketKey,
            request.Start is { } start ? (long)decimal.Ceiling(start.Value / (decimal)UnixNanos.NanosPerMillisecond) : null,
            request.End?.ToMilliseconds(),
            request.Limit,
            ct).ConfigureAwait(false);
        return rates.Cast<IData>().ToList();
    }

    private async Task<IReadOnlyList<IData>> FetchTradesAsync(RequestTradeTicks request, CancellationToken ct)
    {
        Instrument instrument = RequireLoaded(_instruments.Find(request.MarketKey) ?? Services.Cache.Instrument(request.MarketKey), request.MarketKey);

        int page = _config.ProductType == BybitProductType.Spot ? 60 : BybitVenue.TradePage;
        Dictionary<string, string> query = new()
        {
            ["category"] = _http.Category,
            ["symbol"] = BybitVenue.ToRawSymbol(request.MarketKey),
            ["limit"] = Math.Min(page, request.Limit ?? page).ToString(CultureInfo.InvariantCulture),
        };
        JsonElement result = await _http.GetPublicAsync("/v5/market/recent-trade", query, ct).ConfigureAwait(false);
        List<IData> trades = new();
        foreach (JsonElement t in result.GetProperty("list").EnumerateArray())
        {
            if (t.Dec("price") <= 0m || t.Dec("size") <= 0m) { continue; }
            var price = instrument.MakePrice(t.Dec("price"));
            var size = instrument.MakeQuantity(t.Dec("size"));
            if (price.Value <= 0m || size.Value <= 0m) { continue; }
            UnixNanos ts = t.Ms("time");
            trades.Add(new TradeTick(instrument.Id, price, size,
                t.Str("side") == "Buy" ? AggressorSide.Buyer : AggressorSide.Seller, new TradeId(t.Str("execId")), ts, ts));
        }

        trades.Reverse();
        return trades;
    }
}

public sealed class BybitDataClientFactory : IDataClientFactory
{
    public string Name => "BYBIT";

    public Type ConfigType => typeof(BybitDataClientConfig);

    public IDataClient Create(ClientId clientId, DataClientConfig config, TradingRuntimeServices services) =>
        new BybitDataClient(clientId, (BybitDataClientConfig)config, services);
}
