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

namespace Bytex.Adapters.Gate;

/// <summary>
/// Market data from Gate's USDT-settled perpetual contracts: best bid and ask, matched trades, candles, a
/// twenty-level book, and the mark price, index price and funding rate a perpetual is priced against. Bars, funding
/// history and recent trades come over REST.
/// <para>
/// Every size crossing this boundary is converted. The venue counts in CONTRACTS and everything above the adapter
/// counts in base currency, which is the whole of what makes a strategy portable between this venue and the others.
/// </para>
/// <para>
/// The delivery market answers on its own address with the same channel names and the same field names, so
/// <see cref="GateDeliveryDataClient"/> is this client pointed at that address rather than a second copy of it. What
/// really differs there is recorded on that class.
/// </para>
/// </summary>
public class GateFuturesDataClient : DataClientBase
{
    private readonly GateDataClientConfig _config;
    private readonly GateHttp _http;
    private readonly InstrumentProviderBase _instruments;
    private readonly GateCandles _candles = new();
    private readonly HashSet<(string Symbol, Type Kind)> _tickerInterests = new();
    private readonly Dictionary<string, (string Channel, IReadOnlyList<string> Payload)> _subscriptions = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private WebSocketClient? _ws;

    public GateFuturesDataClient(ClientId clientId, GateDataClientConfig config, TradingRuntimeServices services)
        : this(clientId, config, services, GateProductType.Futures)
    {
    }

    /// <summary>
    /// Builds the client for one of the venue's two derivative markets. The product is a constructor argument rather
    /// than read off the configuration alone so that a delivery client cannot be handed a perpetual configuration, or
    /// the other way round, and connect to the wrong market's socket with the right market's contracts loaded.
    /// </summary>
    protected GateFuturesDataClient(ClientId clientId, GateDataClientConfig config, TradingRuntimeServices services, GateProductType product)
        : base(clientId, GateVenue.Venue, services)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        if (_config.ProductType != product)
        {
            throw new ArgumentException(
                $"This client serves Gate's {product} market and the configuration says {_config.ProductType}.",
                nameof(config));
        }

        _http = new GateHttp(config, Log);
        _instruments = product == GateProductType.Delivery
            ? new GateDeliveryInstrumentProvider(_http, config.InstrumentProvider, Log)
            : new GateFuturesInstrumentProvider(_http, config.InstrumentProvider, Log);
    }

    public InstrumentProviderBase Instruments => _instruments;

    /// <summary>Which of the two derivative markets this client is on, which decides every path it asks for.</summary>
    protected GateProductType Product => _config.ProductType;

    public override async Task ConnectAsync(CancellationToken ct)
    {
        await _instruments.InitializeAsync(ct).ConfigureAwait(false);
        foreach (Instrument instrument in _instruments.GetAll())
        {
            HandleInstrument(instrument);
        }

        _ws = new WebSocketClient(
            new WebSocketClientConfig
            {
                Url = new Uri(GateVenue.WsBase(_config)),
                Headers = GateFuturesVenue.DecimalSizes,
                PingMessage = GateStream.Ping(GateStream.FuturesPrefix),
                PingInterval = GateVenue.DefaultPingInterval,
            },
            Log)
        {
            OnText = HandleMessageAsync,
            OnConnected = isReconnect =>
            {
                lock (_gate)
                {
                    foreach (var (channel, payload) in _subscriptions.Values)
                    {
                        _ws?.SendText(GateStream.Subscribe(channel, payload, _http.NowSeconds()));
                    }
                }

                if (isReconnect)
                {
                    NotifyConnected();
                }

                return Task.CompletedTask;
            },
            OnDisconnected = reason =>
            {
                _candles.DiscardForming();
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

        _candles.DiscardForming();
        NotifyDisconnected("disconnect requested");
    }

    protected override void OnDispose()
    {
        _ws?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _http.Dispose();
    }

    public override async Task SubscribeAsync(SubscribeCommand command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        switch (command)
        {
            case SubscribeInstruments:
                await _instruments.LoadAllAsync(ct).ConfigureAwait(false);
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
                Add(GateStream.FuturesPrefix + GateStream.BookTicker, [Raw(q.MarketKey)]);
                break;

            case SubscribeTradeTicks t:
                Add(GateStream.FuturesPrefix + GateStream.Trades, [Raw(t.MarketKey)]);
                break;

            case SubscribeBars b when b.CandleSeries.Spec.PriceType != PriceType.Last:
                Sink.OnSubscriptionFailed(ClientId, command, "Gate candlesticks use the last trade price.");
                break;
            case SubscribeBars b when b.CandleSeries.IsProvider
                && GateVenue.IntervalOrNull(b.CandleSeries.Spec) is { } interval:
                if (Product == GateProductType.Delivery && interval is "3m" or "3d")
                {
                    Sink.OnSubscriptionFailed(ClientId, command, "Gate delivery does not provide three-minute or three-day candles.");
                    break;
                }

                _candles.Track(interval + "_" + Raw(b.CandleSeries.MarketKey), b.CandleSeries);

                // Two elements, an interval and a contract. The venue's documentation shows the joined
                // "1m_BTC_USDT" form that its messages come back under, and sending that as a single element is
                // refused with "request payload does not follow json schema".
                Add(
                    GateStream.FuturesPrefix + GateStream.Candlesticks,
                    [interval, Raw(b.CandleSeries.MarketKey)]);
                break;

            case SubscribeOrderBookDeltas d:
                Add(
                    GateStream.FuturesPrefix + GateStream.OrderBook,
                    [Raw(d.MarketKey), GateStream.DepthLevels, GateStream.FuturesDepthInterval]);
                break;

            // One channel carries the mark price, the index price and the funding rate, so all three subscriptions
            // ask for the same thing and whichever arrives first opens it.
            case SubscribeIndexPrices i:
                Add(GateStream.FuturesPrefix + GateStream.Tickers, [Raw(i.MarketKey)], command.GetType());
                break;
            case SubscribeMarkPrices m:
                Add(GateStream.FuturesPrefix + GateStream.Tickers, [Raw(m.MarketKey)], command.GetType());
                break;

            case SubscribeFundingRates f when Product == GateProductType.Futures:
                Add(GateStream.FuturesPrefix + GateStream.Tickers, [Raw(f.MarketKey)], command.GetType());
                break;

            default:
                Sink.OnSubscriptionFailed(ClientId, command, $"{command.GetType().Name} is not supported by the Gate {Product} data client");
                break;
        }
    }

    public override Task UnsubscribeAsync(UnsubscribeCommand command, CancellationToken ct)
    {
        (string Channel, IReadOnlyList<string> Payload)? topic = command switch
        {
            UnsubscribeQuoteTicks q => (GateStream.FuturesPrefix + GateStream.BookTicker, (IReadOnlyList<string>)[Raw(q.MarketKey)]),
            UnsubscribeTradeTicks t => (GateStream.FuturesPrefix + GateStream.Trades, [Raw(t.MarketKey)]),
            UnsubscribeBars b when b.CandleSeries.IsProvider && b.CandleSeries.Spec.PriceType == PriceType.Last
                && GateVenue.IntervalOrNull(b.CandleSeries.Spec) is { } interval =>
                (GateStream.FuturesPrefix + GateStream.Candlesticks, [interval, Raw(b.CandleSeries.MarketKey)]),
            UnsubscribeOrderBookDeltas d => (GateStream.FuturesPrefix + GateStream.OrderBook, [Raw(d.MarketKey), GateStream.DepthLevels, GateStream.FuturesDepthInterval]),
            UnsubscribeIndexPrices i => (GateStream.FuturesPrefix + GateStream.Tickers, [Raw(i.MarketKey)]),
            UnsubscribeMarkPrices m => (GateStream.FuturesPrefix + GateStream.Tickers, [Raw(m.MarketKey)]),
            UnsubscribeFundingRates f => (GateStream.FuturesPrefix + GateStream.Tickers, [Raw(f.MarketKey)]),
            _ => null,
        };

        if (topic is not { } t2)
        {
            return Task.CompletedTask;
        }

        if (command is UnsubscribeBars ub)
        {
            _candles.Forget(GateVenue.Interval(ub.CandleSeries.Spec) + "_" + Raw(ub.CandleSeries.MarketKey));
        }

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
                if (!_tickerInterests.Remove((t2.Payload[0], kind)) || _tickerInterests.Any(t => t.Symbol == t2.Payload[0]))
                {
                    return Task.CompletedTask;
                }
            }

            if (_subscriptions.Remove(Key(t2.Channel, t2.Payload)))
            {
                _ws?.SendText(GateStream.Subscribe(t2.Channel, t2.Payload, _http.NowSeconds(), subscribe: false));
            }
        }

        return Task.CompletedTask;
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

                case RequestTradeTicks rt:
                    SendResponse(rt, typeof(TradeTick), await FetchTradesAsync(rt, ct).ConfigureAwait(false));
                    break;

                case RequestFundingRates rf when Product == GateProductType.Futures:
                    SendResponse(rf, typeof(FundingRateUpdate), await FetchFundingAsync(rf, ct).ConfigureAwait(false));
                    break;

                case RequestInstruments ris:
                    await _instruments.LoadAllAsync(ct, _config.InstrumentProvider.Filters).ConfigureAwait(false);
                    foreach (Instrument listed in _instruments.GetAll())
                    {
                        HandleInstrument(listed);
                    }

                    SendResponse(ris, typeof(Instrument), []);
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
                    SendErrorResponse(command, $"{command.GetType().Name} is not supported by the Gate {Product} data client");
                    break;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.LogError(e, "Gate {Product} request {Request} failed", Product, command.GetType().Name);
            SendErrorResponse(command, e.Message);
        }
    }

    private async Task<IReadOnlyList<IData>> FetchBarsAsync(RequestBars request, CancellationToken ct)
    {
        Instrument instrument = RequireLoaded(Find(request.CandleSeries.MarketKey), request.CandleSeries.MarketKey);

        IReadOnlyList<Bar> bars = await GateHistory
            .FetchBarsAsync(_http, instrument, request.CandleSeries, request.Start, request.End, request.Limit, Clock.Timestamp, ct)
            .ConfigureAwait(false);

        return [.. bars.Cast<IData>()];
    }

    private async Task<IReadOnlyList<IData>> FetchFundingAsync(RequestFundingRates request, CancellationToken ct)
    {
        IReadOnlyList<FundingRateUpdate> rates = await GateHistory
            .FetchFundingRatesAsync(_http, request.MarketKey, request.Start, request.End, Clock.Timestamp, ct)
            .ConfigureAwait(false);

        int limit = request.Limit ?? rates.Count;
        return [.. (request.Start is null ? rates.TakeLast(limit) : rates.Take(limit)).Cast<IData>()];
    }

    /// <summary>
    /// The recent trades this endpoint keeps. Two things about the row are this market's own and are silent when read
    /// wrongly: the size is SIGNED - negative means the taker sold - and <c>create_time_ms</c> carries a number of
    /// SECONDS with a fraction, despite its name. Reading it as milliseconds puts every trade in January 1970.
    /// </summary>
    private async Task<IReadOnlyList<IData>> FetchTradesAsync(RequestTradeTicks request, CancellationToken ct)
    {
        Instrument instrument = RequireLoaded(Find(request.MarketKey), request.MarketKey);

        return await GateHistory.TradesAsync(
            _http, GateFuturesVenue.Prefix(Product) + "/trades", Raw(request.MarketKey), request,
            row => Trade(instrument, row, row.FractionalSeconds("create_time_ms")), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A derivative trade. The sign of the size is the taker's side and the magnitude is a number of contracts, so
    /// both are read off the one field: there is no side field to fall back on.
    /// </summary>
    private TradeTick? Trade(Instrument instrument, JsonElement row, UnixNanos ts)
    {
        decimal contracts = row.Dec("size");
        if (contracts == 0m || row.Dec("price") <= 0m) { return null; }
        return new TradeTick(
            instrument.Id,
            instrument.MakePrice(row.Dec("price")),
            GateFuturesVenue.MarketQuantity(instrument, Math.Abs(contracts)),
            contracts >= 0m ? AggressorSide.Buyer : AggressorSide.Seller,
            new TradeId(row.Str("id")),
            ts,
            Clock.Timestamp);
    }

    private static string Raw(MarketKey id) => GateFuturesVenue.ToRawSymbol(id);

    private static string Key(string channel, IReadOnlyList<string> payload) => channel + "|" + string.Join('|', payload);

    private Instrument? Find(MarketKey id) => _instruments.Find(id) ?? Services.Cache.Instrument(id);

    private void Add(string channel, IReadOnlyList<string> payload, Type? kind = null)
    {
        lock (_gate)
        {
            if (kind is { } role) { _tickerInterests.Add((payload[0], role)); }
            if (_subscriptions.TryAdd(Key(channel, payload), (channel, payload)))
            {
                _ws?.SendText(GateStream.Subscribe(channel, payload, _http.NowSeconds()));
            }
        }
    }

    private async Task HandleMessageAsync(string text)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            string channel = root.Str("channel");
            string @event = root.Str("event");

            if (root.Has("error"))
            {
                JsonElement error = root.GetProperty("error");
                Log.LogWarning(
                    "Gate {Product} refused the {Channel} subscription with {Code}: {Message}",
                    Product,
                    channel,
                    error.Long("code"),
                    error.Str("message"));
                return;
            }

            // A depth snapshot arrives under "all" here and under "update" on spot, for the same kind of message.
            if ((@event != GateStream.UpdateEvent && @event != GateStream.SnapshotEvent) || !root.Has("result"))
            {
                return;
            }

            JsonElement result = root.GetProperty("result");
            switch (channel)
            {
                case GateStream.FuturesPrefix + GateStream.BookTicker:
                    HandleBookTicker(result);
                    break;

                // These three arrive as ARRAYS of rows where the book ticker arrives as one object, so each row is
                // handled on its own. A candle message carries the previous interval alongside the forming one.
                case GateStream.FuturesPrefix + GateStream.Trades:
                    ForEach(result, HandleTrade);
                    break;
                case GateStream.FuturesPrefix + GateStream.Candlesticks:
                    if (result.ValueKind == JsonValueKind.Array)
                    {
                        foreach (JsonElement row in result.EnumerateArray()) { await HandleCandleAsync(row).ConfigureAwait(false); }
                    }
                    else { await HandleCandleAsync(result).ConfigureAwait(false); }
                    break;
                case GateStream.FuturesPrefix + GateStream.Tickers:
                    UnixNanos envelope = root.Has("time_ms") ? root.Ms("time_ms") : root.Has("time") ? root.Seconds("time") : Clock.Timestamp;
                    ForEach(result, row => HandleTicker(row, envelope));
                    break;

                case GateStream.FuturesPrefix + GateStream.OrderBook:
                    HandleBook(result);
                    break;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            Log.LogWarning(e, "Gate {Product}: unreadable stream message", Product);
        }

        return;
    }

    private static void ForEach(JsonElement result, Action<JsonElement> handle)
    {
        if (result.ValueKind != JsonValueKind.Array)
        {
            handle(result);
            return;
        }

        foreach (JsonElement row in result.EnumerateArray())
        {
            handle(row);
        }
    }

    /// <summary>Best bid and ask, with the sizes in contracts and the timestamp in whole milliseconds.</summary>
    private void HandleBookTicker(JsonElement d)
    {
        if (Find(GateFuturesVenue.ToMarketKey(d.Str("s"))) is not { } instrument)
        {
            return;
        }

        if (d.Dec("b") <= 0m || d.Dec("a") <= 0m || d.Dec("B") <= 0m || d.Dec("A") <= 0m)
        {
            return;
        }

        HandleData(new QuoteTick(
            instrument.Id,
            instrument.MakePrice(d.Dec("b")),
            instrument.MakePrice(d.Dec("a")),
            GateFuturesVenue.MarketQuantity(instrument, d.Dec("B")),
            GateFuturesVenue.MarketQuantity(instrument, d.Dec("A")),
            d.Ms("t"),
            Clock.Timestamp));
    }

    /// <summary>
    /// A trade off the socket. Here <c>create_time_ms</c> really is milliseconds, where the REST row of the same
    /// name is seconds - two units under one name on one market, which is why the two paths read it differently.
    /// </summary>
    private void HandleTrade(JsonElement d)
    {
        if (Find(GateFuturesVenue.ToMarketKey(d.Str("contract"))) is not { } instrument)
        {
            return;
        }

        if (Trade(instrument, d, d.Ms("create_time_ms")) is { } trade) { HandleData(trade); }
    }

    /// <summary>
    /// The forming candle. The perpetual market sends the <c>w</c> flag that says an interval has closed and the
    /// delivery market sends no such field, so the closing is left to <see cref="GateCandles"/>, which closes a
    /// candle on the arrival of a later one wherever the flag is absent.
    /// </summary>
    private async Task HandleCandleAsync(JsonElement d)
    {
        if (_candles.CandleSeriesFor(d.Str("n")) is not { } candleSeries || Find(candleSeries.MarketKey) is not { } instrument)
        {
            return;
        }

        GateCandle candle = new(
            d.Long("t"),
            d.Dec("o"),
            d.Dec("h"),
            d.Dec("l"),
            d.Dec("c"),

            // "v" is a number of contracts here, where on spot it is the quote volume. Same letter, same venue,
            // different market, different meaning - and both are numbers that look plausible either way.
            d.Dec("v"),
            d.Bool("w"));

        var completed = _candles.Accept(candleSeries, candle, out bool forming);
        foreach (GateCandle closed in completed)
        {
            if (Product != GateProductType.Delivery || closed.WindowClosed)
            {
                HandleData(Bar(candleSeries, instrument, closed));
                continue;
            }

            // Delivery has no socket close flag. Read the completed interval before publishing it.
            UnixNanos open = UnixNanos.FromSeconds(closed.OpenSeconds);
            UnixNanos close = open.AddNanos(candleSeries.Spec.IntervalNanos);
            try
            {
                var history = await GateHistory.FetchBarsAsync(_http, instrument, candleSeries,
                    open, open, null, close, CancellationToken.None).ConfigureAwait(false);
                foreach (Bar confirmed in history.Where(b => b.EventTime == close)) { HandleData(confirmed); }
            }
            catch (Exception e) when (e is HttpRequestException or VenueHttpException or GateApiException or TaskCanceledException)
            {
                Log.LogWarning(e, "Could not confirm the closed Gate delivery candle for {Market} at {Close}", instrument.Id, close);
            }
        }

        if (_config.HandleRevisedBars && forming)
        {
            HandleData(Bar(candleSeries, instrument, candle) with { IsRevision = true });
        }
    }

    private Bar Bar(CandleSeries candleSeries, Instrument instrument, GateCandle candle) =>
        new(candleSeries,
            instrument.MakePrice(candle.Open),
            instrument.MakePrice(candle.High),
            instrument.MakePrice(candle.Low),
            instrument.MakePrice(candle.Close),
            GateFuturesVenue.MarketQuantity(instrument, candle.Volume),
            new((candle.OpenSeconds * UnixNanos.NanosPerSecond) + candleSeries.Spec.IntervalNanos),
            Clock.Timestamp);

    /// <summary>
    /// The mark price a contract is liquidated against, the index it is marked from, and - on the perpetual market
    /// only - the funding rate it is being charged. The delivery market sends the same channel with the funding
    /// fields EMPTY STRINGS rather than absent, which is the venue saying a dated contract is not funded; an empty
    /// string parses to zero, so a rate of nought would be published as though it had been measured.
    /// </summary>
    private void HandleTicker(JsonElement d, UnixNanos envelope)
    {
        if (Find(GateFuturesVenue.ToMarketKey(d.Str("contract"))) is not { } instrument)
        {
            return;
        }

        UnixNanos ts = d.Has("t") ? d.Ms("t") : envelope;
        if (d.Dec("mark_price") is var mark && mark > 0m)
        {
            HandleData(new MarkPriceUpdate(instrument.Id, instrument.MakePrice(mark), ts, Clock.Timestamp));
        }

        if (d.Dec("index_price") is var index && index > 0m)
        {
            HandleData(new IndexPriceUpdate(instrument.Id, instrument.MakePrice(index), ts, Clock.Timestamp));
        }

        if (Product == GateProductType.Futures && d.Str("funding_rate") is { Length: > 0 } rate)
        {
            // The rate the venue is currently charging, republished as it moves - not a settlement. What was
            // actually charged at each settlement comes from the funding history endpoint.
            HandleData(new FundingRateUpdate(
                instrument.Id,
                Parse(rate),
                d.Long("funding_next_apply") > 0 ? d.Seconds("funding_next_apply") : null,
                ts,
                Clock.Timestamp));
        }
    }

    private static decimal Parse(string value) =>
        decimal.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out decimal d)
            ? d
            : 0m;

    /// <summary>
    /// A depth snapshot as a quote. The levels are objects with <c>p</c> and <c>s</c> here where spot sends
    /// [price, size] arrays, and <c>s</c> is a number of contracts.
    /// </summary>
    private void HandleBook(JsonElement d)
    {
        if (Find(GateFuturesVenue.ToMarketKey(d.Str("contract"))) is not { } instrument
            || !d.Has("bids") || !d.Has("asks"))
        {
            return;
        }

        var (quote, depth) = GateStream.Snapshot(instrument, d, Clock.Timestamp, derivative: true);
        if (quote is { } best) { HandleData(best); }
        HandleData(depth);
    }
}

/// <summary>
/// Market data from Gate's USDT-settled dated contracts. The same channels and the same field names as the perpetual
/// market, on the venue's own delivery address, which is why this is the perpetual client pointed elsewhere.
/// <para>
/// Two things really differ and both are handled above. There is no funding: the channel that carries a funding rate
/// on the perpetual market sends it as an empty string here, and a dated contract settles at expiry instead - so no
/// funding subscription and no funding request is accepted. And a candle here carries no window-closed flag, where a
/// perpetual candle does, so an interval is closed by the arrival of the next one.
/// </para>
/// </summary>
public sealed class GateDeliveryDataClient : GateFuturesDataClient
{
    public GateDeliveryDataClient(ClientId clientId, GateDataClientConfig config, TradingRuntimeServices services)
        : base(clientId, config, services, GateProductType.Delivery)
    {
    }
}
