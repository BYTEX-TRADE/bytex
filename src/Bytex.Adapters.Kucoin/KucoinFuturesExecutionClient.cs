using System.Globalization;
using System.Text.Json;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Live.Network;
using Microsoft.Extensions.Logging;

namespace Bytex.Adapters.Kucoin;

/// <summary>
/// Order routing and execution reporting for KuCoin's perpetual futures market.
/// <para>
/// Separate from the spot client for the same reason the data clients are separate: a different host, different
/// endpoints, different message shapes, and orders counted in contracts rather than base currency. What it shares
/// with spot is the key and the shape of the envelope.
/// </para>
/// <para>
/// Three things this market requires that spot does not, and all three are hidden here:
/// </para>
/// <para>
/// Every order carries a leverage. The venue uses it to work out the margin to freeze, and it has no default - so
/// the configured leverage supplies one, and it is 1 unless somebody says otherwise. A
/// silent default of anything higher would lever a position nobody asked to lever.
/// </para>
/// <para>
/// Sizes cross in contracts. Everything above the adapter counts in base currency, so a quantity is divided by the
/// contract size on the way out and multiplied by it on the way back - orders, fills and positions alike.
/// </para>
/// <para>
/// And this account holds positions, where a spot account holds only balances.
/// </para>
/// </summary>
public sealed class KucoinFuturesExecutionClient : ExecutionClientBase
{
    private readonly KucoinExecutionClientConfig _config;
    private readonly KucoinHttp _http;
    private readonly KucoinFuturesInstrumentProvider _instruments;
    private readonly HashSet<(VenueOrderId Order, string Trade)> _seenTrades = [];
    private IReadOnlyDictionary<MarketKey, decimal>? _leverages;
    private readonly Dictionary<Currency, AccountBalance> _balances = new();
    private readonly Dictionary<string, ClientOrderId> _stopVenueIds = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private WebSocketClient? _ws;

    public KucoinFuturesExecutionClient(ClientId clientId, KucoinExecutionClientConfig config, TradingRuntimeServices services)
        : base(
            clientId,
            KucoinVenue.Venue,
            new AccountId($"{KucoinVenue.Venue}-FUTURES"),
            AccountType.Margin,
            null,
            OmsType.Netting,
            services)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        if (_config.ProductType != KucoinProductType.Futures)
        {
            throw new ArgumentException(
                $"This client trades KuCoin's futures market and the configuration says {_config.ProductType}. "
                + "The spot market is KucoinExecutionClient.",
                nameof(config));
        }

        _http = new KucoinHttp(config, Log, requireCredentials: true);
        _instruments = new KucoinFuturesInstrumentProvider(_http, config.InstrumentProvider, Log);
    }

    public KucoinFuturesInstrumentProvider Instruments => _instruments;

    // ----- connection -----

    public override async Task ConnectAsync(CancellationToken ct)
    {
        // The venue's clock, measured once here rather than on the first order: a signed request is
        // refused outright when this machine has drifted, and ordinary desktop drift is enough to do it.
        await _http.MeasureClockAsync(ct).ConfigureAwait(false);

        await _instruments.InitializeAsync(ct).ConfigureAwait(false);
        foreach (Instrument instrument in _instruments.GetAll())
        {
            if (Services.Cache.Instrument(instrument.Id) is null)
            {
                (Services.Cache as Core.Caching.Cache)?.AddInstrument(instrument);
            }
        }

        // Before the socket opens and anything can trade. This venue states its ceiling on each contract, and it
        // takes a leverage on EVERY order rather than holding one - so a figure it will not grant is not refused
        // once at connect by the venue, it is quietly lowered on every order that carries it.
        var contracts = _instruments.GetAll().Concat(Services.Cache.Instruments(Venue)).Where(IsContract).DistinctBy(i => i.Id).ToArray();
        LeverageGuard.EnsureGranted(_config.Leverage, contracts, KucoinVenue.Venue.Value);
        // KuCoin applies this value on each submitted order. Publish the exact checked
        // per-contract setting that the order serializer uses.
        _leverages = contracts.ToDictionary(i => i.Id, _ => (decimal)(_config.Leverage ?? KucoinFuturesVenue.DefaultLeverage));

        await PublishAccountStateAsync(ct).ConfigureAwait(false);

        (Uri first, TimeSpan ping) = await KucoinStream.AddressAsync(_http, privateStream: true, _config.BaseUrlWs, ct).ConfigureAwait(false);
        Uri? prepared = first;
        _ws = new WebSocketClient(new WebSocketClientConfig
        {
            Url = new Uri(first.GetLeftPart(UriPartial.Path)),
            UrlProvider = async token =>
            {
                Uri? ready = Interlocked.Exchange(ref prepared, null);
                return ready ?? (await KucoinStream.AddressAsync(_http, privateStream: true, _config.BaseUrlWs, token).ConfigureAwait(false)).Url;
            },
            PingMessage = KucoinStream.PingMessage,
            PingInterval = ping,
        }, Log)
        {
            OnText = HandleMessageAsync,
            OnConnected = isReconnect =>
            {
                foreach (string topic in KucoinFuturesVenue.PrivateTopics)
                {
                    _ws?.SendText(KucoinStream.Subscribe(topic, privateChannel: true));
                }

                if (isReconnect)
                {
                    // The drop marked the client disconnected and the socket reconnects by itself: say so, or the
                    // mark stays for good while orders and fills flow.
                    NotifyConnected();
                }

                return Task.CompletedTask;
            },
            OnDisconnected = reason =>
            {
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

        NotifyDisconnected("disconnect requested");
    }

    protected override void OnDispose()
    {
        _ws?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _http.Dispose();
    }

    // ----- helpers -----

    private static string Raw(MarketKey id) => KucoinFuturesVenue.ToRawSymbol(id);

    private static bool IsContract(Instrument instrument) => instrument.Id.Venue == KucoinVenue.Venue
        && instrument.InstrumentClass is InstrumentClass.Swap or InstrumentClass.Future;

    private Instrument? Find(MarketKey id) =>
        (_instruments.Find(id) ?? Services.Cache.Instrument(id)) is { } instrument && IsContract(instrument) ? instrument : null;

    private Instrument? FindByRaw(string rawSymbol) => Find(KucoinFuturesVenue.ToMarketKey(rawSymbol));

    // ----- the private stream -----

    private Task HandleMessageAsync(string text)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            if (root.Str("type") != "message")
            {
                if (root.Str("type") == "error")
                {
                    Log.LogWarning("KuCoin futures private stream error {Code}: {Data}", root.Str("code"), root.Str("data"));
                }

                return Task.CompletedTask;
            }

            string topic = root.Str("topic");
            JsonElement data = root.GetProperty("data");
            if (topic.StartsWith("/contractMarket/tradeOrders", StringComparison.Ordinal))
            {
                HandleOrderChange(data);
            }
            else if (topic.StartsWith("/contractAccount/wallet", StringComparison.Ordinal))
            {
                HandleWallet(root.Str("subject"), data);
            }
            else if (topic.StartsWith("/contract/position", StringComparison.Ordinal))
            {
                HandlePosition(data);
            }
            else if (topic.StartsWith("/contractMarket/advancedOrders", StringComparison.Ordinal))
            {
                HandleStopOrder(data);
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            Log.LogWarning(e, "KuCoin futures: unreadable private stream message");
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// An order's life on this venue: <c>open</c>, <c>match</c>, <c>update</c>, <c>filled</c>, <c>canceled</c>. The
    /// sizes are contracts and become base currency here, as everywhere else.
    /// </summary>
    private void HandleOrderChange(JsonElement o)
    {
        string clientOid = o.Str("clientOid");
        // An order this node placed, or nothing. A stream carries everything that happens to an ACCOUNT, so an
        // execution for somebody else's order has nothing here to report it against; see OrderPlacedHere.
        if (OrderPlacedHere(clientOid, o.Str("orderId")) is not { } order)
        {
            return;
        }

        ClientOrderId clientOrderId = order.ClientOrderId;
        MarketKey marketKey = order.MarketKey;
        if (Find(marketKey) is not { } instrument)
        {
            return;
        }

        StrategyId strategyId = order.StrategyId;
        VenueOrderId venueOrderId = new(o.Str("orderId"));
        UnixNanos ts = o.Has("ts") ? o.Ns("ts") : o.Has("orderTime") ? o.Ns("orderTime") : Clock.Timestamp;

        switch (o.Str("type"))
        {
            case "open":
                if (order.Status is OrderStatus.Submitted or OrderStatus.Initialized)
                {
                    GenerateOrderAccepted(strategyId, marketKey, clientOrderId, venueOrderId, ts);
                }

                break;

            case "match":
                HandleMatch(o, order, strategyId, marketKey, clientOrderId, venueOrderId, instrument, ts);
                break;

            case "update" when !order.IsClosed:
                Quantity quantity = o.Dec("size") > 0m ? KucoinFuturesVenue.ToQuantity(instrument, o.Dec("size")) : order.Quantity;
                Price? price = o.Dec("price") > 0m ? instrument.MakePrice(o.Dec("price")) : order.Price;
                Price? trigger = o.Dec("stopPrice") > 0m ? instrument.MakePrice(o.Dec("stopPrice")) : order.TriggerPrice;
                if (order.Status == OrderStatus.PendingUpdate || quantity != order.Quantity || price != order.Price
                    || trigger != order.TriggerPrice || order.VenueOrderId != venueOrderId)
                {
                    GenerateOrderUpdated(strategyId, marketKey, clientOrderId, venueOrderId, quantity, price, trigger, ts);
                }

                break;

            case "filled":
                // The venue says an order is done; the fills themselves arrived as matches.
                break;

            case "canceled" when !order.IsClosed:
                GenerateOrderCanceled(strategyId, marketKey, clientOrderId, venueOrderId, ts);
                break;
        }
    }

    private void HandleMatch(JsonElement o, Order? order, StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId venueOrderId, Instrument instrument, UnixNanos ts)
    {
        if (o.Dec("matchSize") <= 0m || o.Dec("matchPrice") <= 0m) { return; }
        Quantity filled = KucoinFuturesVenue.ToQuantity(instrument, o.Dec("matchSize"));
        Price price = instrument.MakePrice(o.Dec("matchPrice"));
        if (filled.Value == 0m || price.Value <= 0m) { return; }

        string tradeId = o.Str("tradeId");
        if (tradeId.Length > 0)
        {
            lock (_gate)
            {
                if (!_seenTrades.Add((venueOrderId, tradeId)))
                {
                    return;
                }
            }
        }

        OrderSide side = o.Str("side") == "buy" ? OrderSide.Buy : OrderSide.Sell;
        LiquiditySide liquidity = Json.Liquidity(o);

        // The order stream carries no fee on this market either, so the commission comes from the instrument's own
        // rate. A fill report read over REST carries the venue's figure and reconciliation replaces this with it.
        Money commission = instrument.CalculateCommission(filled, price, liquidity);

        GenerateOrderFilled(
            strategyId,
            marketKey,
            clientOrderId,
            venueOrderId,
            null,
            new TradeId(tradeId.Length > 0 ? tradeId : Guid.NewGuid().ToString("N")),
            side,
            order?.Type ?? OrderType.Market,
            filled,
            price,
            instrument.QuoteCurrency,
            commission,
            liquidity,
            ts);
    }

    /// <summary>A stop order on this market reports under its venue id, so the engine's id is looked up.</summary>
    private void HandleStopOrder(JsonElement o)
    {
        string venueId = o.Str("orderId");
        ClientOrderId? clientOrderId;
        lock (_gate)
        {
            clientOrderId = _stopVenueIds.TryGetValue(venueId, out ClientOrderId held) ? held : null;
        }

        Order? order = clientOrderId is { } id
            ? Services.Cache.Order(id)
            : OrderPlacedHere(o.Str("clientOid"), venueId);
        if (order is null || order.IsClosed || !IsContractOrder(order) || venueId.Length == 0)
        {
            return;
        }

        UnixNanos ts = o.Has("ts") ? o.Ns("ts") : Clock.Timestamp;
        if (o.Str("type") is "cancel" or "canceled")
        {
            GenerateOrderCanceled(order.StrategyId, order.MarketKey, order.ClientOrderId, new VenueOrderId(venueId), ts);
        }
        else if (o.Str("type") == "triggered" && order.Status is OrderStatus.Initialized or OrderStatus.Submitted or OrderStatus.Accepted or OrderStatus.PendingUpdate)
        {
            GenerateOrderTriggered(order.StrategyId, order.MarketKey, order.ClientOrderId, new VenueOrderId(venueId), ts);
        }
    }

    private bool IsContractOrder(Order order)
    {
        return order.Type is OrderType.StopMarket or OrderType.StopLimit or OrderType.MarketIfTouched or OrderType.LimitIfTouched
            && Find(order.MarketKey) is not null;
    }

    private void HandleWallet(string subject, JsonElement w)
    {
        if (!w.Has("currency") || (!w.Has("walletBalance") && !w.Has("availableBalance")))
        {
            return;
        }

        Currency currency = Currency.FromCode(w.Str("currency"));
        decimal total = w.Has("walletBalance") ? w.Dec("walletBalance") : w.Dec("availableBalance") + w.Dec("holdBalance");
        decimal available = w.Has("availableBalance") ? w.Dec("availableBalance") : total;
        List<AccountBalance> all;
        lock (_gate)
        {
            _balances[currency] = AccountBalance.Of(new Money(total, currency), new Money(Math.Max(0m, total - available), currency));
            all = _balances.Values.ToList();
        }

        GenerateAccountState(all, [], reported: true, w.Has("timestamp") ? w.Ms("timestamp") : Clock.Timestamp, leverages: _leverages);
        Log.LogDebug("KuCoin futures wallet {Subject}: {Currency} {Total}", subject, currency.Code, total);
    }

    private void HandlePosition(JsonElement p)
    {
        if (!p.Has("symbol"))
        {
            return;
        }

        Instrument? instrument = FindByRaw(p.Str("symbol"));
        if (instrument is null)
        {
            return;
        }

        decimal contracts = p.Has("currentQty") ? p.Dec("currentQty") : 0m;
        Log.LogDebug(
            "KuCoin futures position {Instrument}: {Quantity}",
            instrument.Id,
            KucoinFuturesVenue.ToQuantity(instrument, Math.Abs(contracts)));
    }

    private async Task PublishAccountStateAsync(CancellationToken ct)
    {
        try
        {
            List<AccountBalance> all = new();
            lock (_gate)
            {
                _balances.Clear();
            }

            foreach (string currency in KucoinFuturesVenue.SettlementCurrencies)
            {
                JsonElement data = await _http
                    .GetSignedAsync("/api/v1/account-overview", new Dictionary<string, string> { ["currency"] = currency }, ct)
                    .ConfigureAwait(false);

                if (data.ValueKind != JsonValueKind.Object || !data.Has("accountEquity"))
                {
                    continue;
                }

                Currency c = Currency.FromCode(currency);
                decimal equity = data.Dec("accountEquity");
                decimal available = data.Has("availableBalance") ? data.Dec("availableBalance") : equity;
                lock (_gate)
                {
                    _balances[c] = AccountBalance.Of(new Money(equity, c), new Money(Math.Max(0m, equity - available), c));
                    all = _balances.Values.ToList();
                }
            }

            GenerateAccountState(all, [], reported: true, Clock.Timestamp, leverages: _leverages);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.LogError(e, "Failed to load KuCoin futures account state");
        }
    }

    // ----- commands -----

    public override async Task SubmitOrderAsync(SubmitOrder command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        Order order = command.Order;
        Instrument? instrument = Find(order.MarketKey);
        if (instrument is null)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, $"instrument {order.MarketKey} unknown to the KuCoin futures client", Clock.Timestamp);
            return;
        }

        if (order.DisplayQuantity is not null)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "The KuCoin futures adapter cannot represent a display quantity.", Clock.Timestamp);
            return;
        }

        if (order.IsPostOnly && order.TimeInForce is (TimeInForce.Ioc or TimeInForce.Fok))
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "A post-only KuCoin order cannot use an immediate lifetime.", Clock.Timestamp);
            return;
        }

        if (order.ClientOrderId.Value.Length > KucoinVenue.MaxClientOrderIdLength)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, $"KuCoin accepts client order ids of at most {KucoinVenue.MaxClientOrderIdLength} characters", Clock.Timestamp);
            return;
        }

        bool stop = order.Type is OrderType.StopMarket or OrderType.StopLimit or OrderType.MarketIfTouched or OrderType.LimitIfTouched;
        if (order.Type is not (OrderType.Market or OrderType.Limit) && !stop)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, $"order type {order.Type} is not supported by KuCoin futures", Clock.Timestamp);
            return;
        }

        if (order.IsQuoteQuantity)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "KuCoin futures sizes an order in contracts, so a quote quantity cannot be sent", Clock.Timestamp);
            return;
        }

        Dictionary<string, object> body;
        try
        {
            body = Body(order, instrument, order.Quantity, order.Price, order.TriggerPrice);
        }
        catch (ArgumentException e)
        {
            // A quantity that is not a whole number of contracts, which the engine should have rounded already.
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, e.Message, Clock.Timestamp);
            return;
        }

        GenerateOrderSubmitted(order.StrategyId, order.MarketKey, order.ClientOrderId, Clock.Timestamp);
        try
        {
            JsonElement data = await _http.PostSignedAsync("/api/v1/orders", body, ct).ConfigureAwait(false);
            if (stop && data.Str("orderId") is { Length: > 0 } stopId)
            {
                // A stop order's stream messages name the venue id only, so it is learnt here from the answer.
                lock (_gate)
                {
                    _stopVenueIds[stopId] = order.ClientOrderId;
                }

                if (order.Status is OrderStatus.Initialized or OrderStatus.Released or OrderStatus.Submitted)
                {
                    GenerateOrderAccepted(order.StrategyId, order.MarketKey, order.ClientOrderId, new VenueOrderId(stopId), Clock.Timestamp);
                }
            }
        }
        catch (KucoinApiException e)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, e.Msg.Length > 0 ? e.Msg : e.Message, Clock.Timestamp);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, e.Message, Clock.Timestamp);
        }
    }

    /// <summary>
    /// The request body of an order. Two things here are this market's own: the size is a whole number of contracts,
    /// and a leverage has to be stated because the venue freezes margin against it and supplies no default.
    /// </summary>
    private Dictionary<string, object> Body(Order order, Instrument instrument, Quantity quantity, Price? price, Price? trigger)
    {
        Dictionary<string, object> body = new(StringComparer.Ordinal)
        {
            ["clientOid"] = order.ClientOrderId.Value,
            ["symbol"] = instrument.RawSymbol!.Value,
            ["side"] = order.IsBuy ? "buy" : "sell",
            ["leverage"] = _config.Leverage ?? KucoinFuturesVenue.DefaultLeverage,
            ["size"] = KucoinFuturesVenue.ToContracts(instrument, quantity),
        };

        if (order.IsReduceOnly)
        {
            body["reduceOnly"] = true;
        }

        bool limit = order.Type is OrderType.Limit or OrderType.StopLimit or OrderType.LimitIfTouched;
        body["type"] = limit ? "limit" : "market";
        if (limit)
        {
            body["price"] = Json.Fmt(price!.Value.Value);
            switch (order.TimeInForce)
            {
                case TimeInForce.Ioc:
                    body["timeInForce"] = "IOC";
                    break;
                case TimeInForce.Gtc:
                    body["timeInForce"] = "GTC";
                    break;
                default:
                    throw new ArgumentException($"Unsupported KuCoin futures limit duration {order.TimeInForce}.", nameof(order));
            }

            if (order.IsPostOnly && order.TimeInForce is not TimeInForce.Ioc)
            {
                body["postOnly"] = true;
            }
        }

        if (trigger is { } stopPrice)
        {
            // "up" triggers when the price rises to the stop, "down" when it falls to it. A sell stop and a buy
            // if-touched wait for a fall; a buy stop and a sell if-touched wait for a rise. Spot calls the same two
            // directions "loss" and "entry", which is why neither name is shared between the clients.
            bool waitsForARise = order.Type switch
            {
                OrderType.StopMarket or OrderType.StopLimit => order.IsBuy,
                _ => !order.IsBuy,
            };

            body["stop"] = waitsForARise ? "up" : "down";
            body["stopPrice"] = Json.Fmt(stopPrice.Value);
            body["stopPriceType"] = order.TriggerType switch
            {
                TriggerType.LastPrice => "TP",
                TriggerType.IndexPrice => "IP",
                TriggerType.Default or TriggerType.MarkPrice => KucoinFuturesVenue.StopPriceType,
                _ => throw new ArgumentException($"Unsupported KuCoin futures trigger {order.TriggerType}.", nameof(order)),
            };
        }

        return body;
    }

    public override Task ModifyOrderAsync(ModifyOrder command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);

        // The venue has no amend on this market at all - not for plain orders, which spot can amend, and not for
        // stops. Saying so is the honest answer; a cancel-and-replace here would leave a perpetual position
        // unprotected for the length of two requests without the caller having asked for that.
        GenerateOrderModifyRejected(
            Services.Cache.Order(command.ClientOrderId)?.StrategyId ?? command.StrategyId,
            command.MarketKey,
            command.ClientOrderId,
            command.VenueOrderId,
            "KuCoin futures cannot change an order once it is placed; cancel it and submit a new one",
            Clock.Timestamp);

        return Task.CompletedTask;
    }

    public override async Task CancelOrderAsync(CancelOrder command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        GenerateOrderPendingCancel(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, Clock.Timestamp);
        try
        {
            try
            {
                await _http.DeleteSignedAsync("/api/v1/orders/client-order/" + Uri.EscapeDataString(command.ClientOrderId.Value),
                    new Dictionary<string, string> { ["symbol"] = KucoinFuturesVenue.ToRawSymbol(command.MarketKey) }, ct)
                    .ConfigureAwait(false);
            }
            catch (KucoinApiException) when (command.VenueOrderId is { } venue)
            {
                // A restored order's local id may never have been sent to the venue.
                // Retry only on an explicit refusal, never on a transport failure.
                await _http.DeleteSignedAsync("/api/v1/orders/" + Uri.EscapeDataString(venue.Value), null, ct)
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                "KuCoin cancel outcome unconfirmed. Reconcile before retrying.", Clock.Timestamp);
            if (ct.IsCancellationRequested) { throw; }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                e is KucoinApiException { Msg.Length: > 0 } api ? api.Msg : e.Message, Clock.Timestamp);
        }
    }

    public override async Task CancelAllOrdersAsync(CancelAllOrders command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.OrderSide is not null)
        {
            await base.CancelAllOrdersAsync(command, ct).ConfigureAwait(false);
            return;
        }

        Dictionary<string, string> query = new(StringComparer.Ordinal) { ["symbol"] = Raw(command.MarketKey) };
        try
        {
            await _http.DeleteSignedAsync("/api/v1/orders", query, ct).ConfigureAwait(false);
        }
        catch (KucoinApiException e)
        {
            Log.LogWarning("KuCoin futures refused a cancel-all for {Instrument}: {Reason}", command.MarketKey, e.Msg);
        }

        try
        {
            await _http.DeleteSignedAsync("/api/v1/stopOrders", query, ct).ConfigureAwait(false);
        }
        catch (KucoinApiException e)
        {
            Log.LogWarning("KuCoin futures refused a stop cancel-all for {Instrument}: {Reason}", command.MarketKey, e.Msg);
        }
    }

    // ----- reports -----

    public override async Task<ExecutionMassStatus?> GenerateMassStatusAsync(UnixNanos? since, CancellationToken ct)
    {
        List<OrderStatusReport> orders = [.. await GenerateOrderStatusReportsAsync(null, since, null, openOnly: true, ct).ConfigureAwait(false)];
        UnixNanos? fillsFrom = await AddUnacknowledgedOrderReportsAsync(orders, since, ct).ConfigureAwait(false);
        IReadOnlyList<FillReport> fills = await GenerateFillReportsAsync(null, null, fillsFrom, null, ct).ConfigureAwait(false);
        IReadOnlyList<PositionStatusReport> positions = await GeneratePositionStatusReportsAsync(null, null, null, ct).ConfigureAwait(false);
        return new ExecutionMassStatus(ClientId, AccountId, Venue, orders, fills, positions, Clock.Timestamp, Guid.NewGuid());
    }

    /// <summary>
    /// An order still Submitted may have filled before it was ever acknowledged. The open orders do not list it and a
    /// fill does not carry the id this node sent, so it has to be asked for by that id.
    /// Returns where the fills have to be read from to cover every order found this way.
    /// </summary>
    private async Task<UnixNanos?> AddUnacknowledgedOrderReportsAsync(List<OrderStatusReport> orders, UnixNanos? since, CancellationToken ct)
    {
        foreach (Order order in Services.Cache.OrdersInflight(Venue))
        {
            if (order.Status != OrderStatus.Submitted || order.AccountId != AccountId ||
                orders.Any(o => o.ClientOrderId == order.ClientOrderId))
            {
                continue;
            }

            try
            {
                if (await GenerateOrderStatusReportAsync(order.MarketKey, order.ClientOrderId, order.VenueOrderId, ct).ConfigureAwait(false) is { } report
                    && report.ClientOrderId == order.ClientOrderId)
                {
                    orders.Add(report);
                    // The minute allows for a venue clock behind this one.
                    UnixNanos from = new(order.CreatedTime.Value - 60 * UnixNanos.NanosPerSecond);
                    since = since > from ? from : since;
                }
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                Log.LogWarning(e, "KuCoin Futures could not look up {ClientOrderId}", order.ClientOrderId);
            }
        }

        return since;
    }

    public override async Task<OrderStatusReport?> GenerateOrderStatusReportAsync(MarketKey marketKey, ClientOrderId? clientOrderId, VenueOrderId? venueOrderId, CancellationToken ct)
    {
        if (clientOrderId is { } c)
        {
            try
            {
                JsonElement byClient = await _http
                    .GetSignedAsync("/api/v1/orders/byClientOid", new Dictionary<string, string> { ["clientOid"] = c.Value }, ct)
                    .ConfigureAwait(false);
                if (byClient.ValueKind == JsonValueKind.Object && ParseOrder(byClient) is { } report)
                {
                    return report;
                }
            }
            catch (KucoinApiException)
            {
                // Adopted orders can still be resolved by their venue id.
            }
        }

        try
        {
            if (venueOrderId is { } v)
            {
                JsonElement byId = await _http
                    .GetSignedAsync("/api/v1/orders/" + Uri.EscapeDataString(v.Value), null, ct)
                    .ConfigureAwait(false);

                return byId.ValueKind == JsonValueKind.Object ? ParseOrder(byId) : null;
            }
        }
        catch (KucoinApiException)
        {
            return null;
        }

        return null;
    }

    public override async Task<IReadOnlyList<OrderStatusReport>> GenerateOrderStatusReportsAsync(MarketKey? marketKey, UnixNanos? start, UnixNanos? end, bool openOnly, CancellationToken ct)
    {
        if (start > end) { return []; }
        Dictionary<string, string> query = new(StringComparer.Ordinal) { ["pageSize"] = "200" };

        if (marketKey is { } id)
        {
            query["symbol"] = Raw(id);
        }

        Dictionary<VenueOrderId, OrderStatusReport> reports = [];
        async Task ReadOrders(string path, string? status, long? from = null, long? through = null)
        {
            var parameters = new Dictionary<string, string>(query, StringComparer.Ordinal);
            if (status is not null)
            {
                parameters["status"] = status;
            }

            if (from.HasValue) { parameters["startAt"] = from.Value.ToString(CultureInfo.InvariantCulture); }
            if (through.HasValue) { parameters["endAt"] = through.Value.ToString(CultureInfo.InvariantCulture); }
            await foreach (var row in Pages(path, parameters, ct).ConfigureAwait(false))
            {
                if (ParseOrder(row) is not { } report || (marketKey.HasValue && report.MarketKey != marketKey)
                    || (openOnly && !report.IsOpen)) { continue; }
                if ((row.Has("updatedAt") || row.Has("createdAt")) && (report.TsLast < start || report.TsLast > end)) { continue; }
                reports.TryAdd(report.VenueOrderId, report);
            }
        }

        await ReadOrders("/api/v1/orders", "active").ConfigureAwait(false);
        if (!openOnly)
        {
            // Use conservative, disjoint day windows for the completed history.
            // Active orders and outstanding stops remain independent of venue time filters.
            long? from = start?.ToMilliseconds();
            long? through = end?.ToMilliseconds();
            if (from.HasValue && through.HasValue)
            {
                const long day = 86_400_000;
                for (long cursor = from.Value; cursor <= through.Value; cursor += day)
                {
                    await ReadOrders("/api/v1/orders", "done", cursor, Math.Min(cursor + day - 1, through.Value)).ConfigureAwait(false);
                }
            }
            else
            {
                await ReadOrders("/api/v1/orders", "done", from, through).ConfigureAwait(false);
            }
        }

        await ReadOrders("/api/v1/stopOrders", null).ConfigureAwait(false);
        return [.. reports.Values];
    }

    public override async Task<IReadOnlyList<FillReport>> GenerateFillReportsAsync(MarketKey? marketKey, VenueOrderId? venueOrderId, UnixNanos? start, UnixNanos? end, CancellationToken ct)
    {
        Dictionary<string, string> query = new(StringComparer.Ordinal) { ["pageSize"] = "200" };
        if (marketKey is { } id)
        {
            query["symbol"] = Raw(id);
        }

        if (venueOrderId is { } v)
        {
            query["orderId"] = v.Value;
        }

        if (start is { } s)
        {
            query["startAt"] = s.ToMilliseconds().ToString(CultureInfo.InvariantCulture);
        }

        if (end is { } e)
        {
            query["endAt"] = e.ToMilliseconds().ToString(CultureInfo.InvariantCulture);
        }

        List<FillReport> fills = new();
        HashSet<(string Order, string Trade)> seen = [];
        await foreach (JsonElement x in Pages("/api/v1/fills", query, ct).ConfigureAwait(false))
        {
            Instrument? instrument = FindByRaw(x.Str("symbol"));
            UnixNanos time = x.Has("tradeTime") ? x.Ns("tradeTime") : x.Ms("createdAt");
            decimal size = x.Dec("size");
            decimal price = x.Dec("price");
            if (instrument is null || time < start || time > end || size <= 0m || price <= 0m
                || !seen.Add((x.Str("orderId"), x.Str("tradeId"))))
            {
                continue;
            }

            Currency feeCurrency = x.Str("feeCurrency").Length > 0 ? Currency.FromCode(x.Str("feeCurrency")) : instrument.QuoteCurrency;
            fills.Add(new FillReport(
                AccountId,
                instrument.Id,
                new VenueOrderId(x.Str("orderId")),
                new TradeId(x.Str("tradeId")),
                x.Str("side") == "buy" ? OrderSide.Buy : OrderSide.Sell,
                KucoinFuturesVenue.ToQuantity(instrument, size),
                instrument.MakePrice(price),
                new Money(x.Dec("fee"), feeCurrency),
                Json.Liquidity(x),
                time,
                Clock.Timestamp,
                Guid.NewGuid(),
                null));
        }

        return fills;
    }

    /// <summary>
    /// What the account holds, which a spot account never has. The venue counts a position in contracts and signs it
    /// - negative is short - so the size becomes base currency here and the sign becomes the side.
    /// </summary>
    public override async Task<IReadOnlyList<PositionStatusReport>> GeneratePositionStatusReportsAsync(MarketKey? marketKey, UnixNanos? start, UnixNanos? end, CancellationToken ct)
    {
        List<PositionStatusReport> reports = new();
        JsonElement data = await _http.GetSignedAsync("/api/v1/positions", null, ct).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Array)
        {
            return reports;
        }

        foreach (JsonElement p in data.EnumerateArray())
        {
            Instrument? instrument = FindByRaw(p.Str("symbol"));
            if (instrument is null || (marketKey is { } wanted && instrument.Id != wanted))
            {
                continue;
            }

            decimal contracts = p.Has("currentQty") ? p.Dec("currentQty") : 0m;
            if (contracts == 0m)
            {
                // Flat is still a position the venue lists, and reporting it keeps reconciliation able to close one
                // this node thinks is open.
                reports.Add(new PositionStatusReport(
                    AccountId,
                    instrument.Id,
                    PositionSide.Flat,
                    instrument.MakeQuantity(0m),
                    Clock.Timestamp,
                    Clock.Timestamp,
                    Guid.NewGuid()));
                continue;
            }

            reports.Add(new PositionStatusReport(
                AccountId,
                instrument.Id,
                contracts > 0m ? PositionSide.Long : PositionSide.Short,
                KucoinFuturesVenue.ToQuantity(instrument, Math.Abs(contracts)),
                Clock.Timestamp,
                Clock.Timestamp,
                Guid.NewGuid(),
                null,
                p.Has("avgEntryPrice") ? p.Dec("avgEntryPrice") : null));
        }

        return reports;
    }

    /// <summary>The venue pages some answers in an <c>items</c> array and returns others bare.</summary>
    private async IAsyncEnumerable<JsonElement> Pages(
        string path, Dictionary<string, string> parameters,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        const int maxPages = 10_000;
        for (int page = 1; page <= maxPages; page++)
        {
            parameters["currentPage"] = page.ToString(CultureInfo.InvariantCulture);
            JsonElement data = await _http.GetSignedAsync(path, parameters, ct).ConfigureAwait(false);
            if (data.ValueKind == JsonValueKind.Object && data.Has("currentPage") && data.Long("currentPage") != page)
            {
                throw new InvalidOperationException("KuCoin returned an unexpected reconciliation page.");
            }

            foreach (var item in Items(data))
            {
                yield return item;
            }

            if (data.ValueKind != JsonValueKind.Object || page >= data.Long("totalPage"))
            {
                yield break;
            }
        }

        throw new InvalidOperationException("KuCoin reconciliation exceeded the page safety limit.");
    }

    private static IEnumerable<JsonElement> Items(JsonElement data)
    {
        if (data.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in data.EnumerateArray())
            {
                yield return item;
            }

            yield break;
        }

        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("items", out JsonElement items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in items.EnumerateArray())
            {
                yield return item;
            }
        }
    }

    private OrderStatusReport? ParseOrder(JsonElement o)
    {
        Instrument? instrument = FindByRaw(o.Str("symbol"));
        if (instrument is null)
        {
            return null;
        }

        string clientOid = o.Str("clientOid");
        bool limit = o.Str("type") == "limit";
        decimal price = o.Dec("price");
        decimal trigger = o.Dec("stopPrice");
        Quantity size = KucoinFuturesVenue.ToQuantity(instrument, o.Dec("size"));
        Quantity filled = KucoinFuturesVenue.ToQuantity(instrument, o.Dec("dealSize"));
        decimal dealValue = o.Dec("dealValue");

        bool touched = (o.Str("side"), o.Str("stop")) is ("sell", "up") or ("buy", "down");
        OrderType type = (trigger > 0m, limit) switch
        {
            (true, true) when touched => OrderType.LimitIfTouched,
            (true, false) when touched => OrderType.MarketIfTouched,
            (true, true) => OrderType.StopLimit,
            (true, false) => OrderType.StopMarket,
            (false, true) => OrderType.Limit,
            _ => OrderType.Market,
        };

        bool active = !o.Has("isActive") || o.Bool("isActive");
        OrderStatus status = !active
            ? (filled.Value >= size.Value && size.Value > 0m ? OrderStatus.Filled : OrderStatus.Canceled)
            : filled.Value > 0m ? OrderStatus.PartiallyFilled
            : OrderStatus.Accepted;

        UnixNanos created = o.Has("createdAt") ? o.Ms("createdAt") : Clock.Timestamp;
        UnixNanos updated = o.Has("updatedAt") ? o.Ms("updatedAt") : created;

        return new OrderStatusReport(
            AccountId,
            instrument.Id,
            clientOid.Length == 0 ? null : new ClientOrderId(clientOid),
            new VenueOrderId(o.Str("id")),
            o.Str("side") == "buy" ? OrderSide.Buy : OrderSide.Sell,
            type,
            o.Str("timeInForce") == "IOC" ? TimeInForce.Ioc : TimeInForce.Gtc,
            status,
            size,
            filled,
            created,
            updated,
            Clock.Timestamp,
            Guid.NewGuid(),
            limit && price > 0m ? instrument.MakePrice(price) : null,
            trigger > 0m ? instrument.MakePrice(trigger) : null,
            o.Str("stopPriceType") switch
            {
                "IP" => TriggerType.IndexPrice,
                "TP" => TriggerType.LastPrice,
                "MP" => TriggerType.MarkPrice,
                _ => TriggerType.Default,
            },
            null,
            TrailingOffsetType.Price,
            null,
            filled.Value > 0m && dealValue > 0m ? dealValue / filled.Value : null,
            o.Has("postOnly") && o.Bool("postOnly"),
            o.Has("reduceOnly") && o.Bool("reduceOnly"),
            null,
            null,
            ContingencyType.None,
            null);
    }
}
