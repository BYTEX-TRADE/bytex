using System.Globalization;
using System.Text.Json;
using Bytex.Core.Adapters;
using Bytex.Core.Model;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Reports;
using Bytex.Live.Network;
using Microsoft.Extensions.Logging;

namespace Bytex.Adapters.Kucoin;

/// <summary>
/// Order routing and execution reporting for a KuCoin spot trading account. Plain orders go through the venue's
/// high-frequency order endpoints; orders with a trigger price are the venue's stop orders, which live in a list of their
/// own until they trigger.
/// </summary>
public sealed class KucoinExecutionClient : ExecutionClientBase
{
    private readonly KucoinExecutionClientConfig _config;
    private readonly KucoinHttp _http;
    private readonly KucoinInstrumentProvider _instruments;
    private readonly HashSet<string> _seenTrades = new(StringComparer.Ordinal);
    private readonly Dictionary<Currency, AccountBalance> _balances = new();

    // The venue cannot modify a stop order, so a modification cancels it and places a new one. The new one needs a client
    // id of its own; the engine goes on knowing the order by the id it gave it. These three maps hold that translation.
    private readonly Dictionary<string, ClientOrderId> _engineIds = new(StringComparer.Ordinal);
    private readonly Dictionary<ClientOrderId, string> _venueOids = new();
    private readonly Dictionary<string, ClientOrderId> _stopVenueIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _retiredStops = new(StringComparer.Ordinal);
    private readonly Dictionary<ClientOrderId, int> _replacements = new();
    private readonly object _gate = new();
    private WebSocketClient? _ws;

    public KucoinExecutionClient(ClientId clientId, KucoinExecutionClientConfig config, TradingRuntimeServices services)
        : base(clientId, KucoinVenue.Venue, new AccountId($"{KucoinVenue.Venue}-SPOT"), AccountType.Cash, null, OmsType.Netting, services)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _http = new KucoinHttp(config, Log, requireCredentials: true);
        _instruments = new KucoinInstrumentProvider(_http, config.InstrumentProvider, Log);
    }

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
                foreach (string topic in new[] { "/spotMarket/tradeOrdersV2", "/account/balance", "/spotMarket/advancedOrders" })
                {
                    _ws?.SendText(KucoinStream.Subscribe(topic, privateChannel: true));
                }

                if (isReconnect)
                {
                    // The drop marked the client disconnected and the socket reconnects by itself: say so, or the mark stays for good while orders and fills flow.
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

    // ----- Private stream -----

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
                    Log.LogError("KuCoin private stream error {Code}: {Data}", root.Str("code"), root.Str("data"));
                }

                return Task.CompletedTask;
            }

            JsonElement data = root.GetProperty("data");
            switch (root.Str("topic"))
            {
                case "/spotMarket/tradeOrdersV2":
                    HandleOrderChange(data);
                    break;
                case "/spotMarket/advancedOrders":
                    HandleStopOrder(data);
                    break;
                case "/account/balance":
                    HandleBalance(data);
                    break;
            }
        }
        catch (Exception e)
        {
            Log.LogWarning(e, "Failed to parse KuCoin private message: {Text}", LogText.Truncate(text, LogText.MaxMessageLength));
        }

        return Task.CompletedTask;
    }

    private void HandleOrderChange(JsonElement o)
    {
        string clientOid = o.Str("clientOid");
        // An order this node placed, or nothing. A stream carries everything that happens to an ACCOUNT, so an
        // execution for somebody else's order has nothing here to report it against; see OrderPlacedHere.
        if (OrderPlacedHere(clientOid.Length == 0 ? null : EngineId(clientOid).Value, o.Str("orderId")) is not { } order)
        {
            return;
        }

        ClientOrderId clientOrderId = order.ClientOrderId;
        MarketKey marketKey = order.MarketKey;
        StrategyId strategyId = order.StrategyId;
        VenueOrderId venueOrderId = new(o.Str("orderId"));
        UnixNanos ts = o.Has("ts") ? o.Ns("ts") : Clock.Timestamp;

        switch (o.Str("type"))
        {
            case "received":
            case "open":
                // A market order is never "open"; "received" is the only acceptance it gets before it matches.
                if (order.Status is OrderStatus.Submitted or OrderStatus.Initialized)
                {
                    GenerateOrderAccepted(strategyId, marketKey, clientOrderId, venueOrderId, ts);
                }

                break;
            case "match":
                HandleMatch(o, order, strategyId, marketKey, clientOrderId, venueOrderId, ts);
                break;
            case "update" when !order.IsClosed:
                if ((_instruments.Find(marketKey) ?? Services.Cache.Instrument(marketKey)) is { } instrument)
                {
                    Quantity size = o.Dec("size") > 0m ? instrument.MakeQuantity(o.Dec("size")) : order.Quantity;
                    Price? price = o.Dec("price") > 0m ? instrument.MakePrice(o.Dec("price")) : order.Price;
                    Price? trigger = o.Dec("stopPrice") > 0m ? instrument.MakePrice(o.Dec("stopPrice")) : order.TriggerPrice;
                    if (order.Status == OrderStatus.PendingUpdate || size != order.Quantity || price != order.Price
                        || trigger != order.TriggerPrice || order.VenueOrderId != venueOrderId)
                    {
                        GenerateOrderUpdated(strategyId, marketKey, clientOrderId, venueOrderId, size, price, trigger, ts);
                    }
                }

                break;
            case "canceled" when !order.IsClosed:
                GenerateOrderCanceled(strategyId, marketKey, clientOrderId, venueOrderId, ts);
                break;
        }
    }

    private void HandleMatch(JsonElement o, Order? order, StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId venueOrderId, UnixNanos ts)
    {
        Instrument? instrument = _instruments.Find(marketKey) ?? Services.Cache.Instrument(marketKey);
        if (instrument is null)
        {
            return;
        }

        decimal price = o.Dec("matchPrice");
        decimal size = o.Dec("matchSize");
        if (price <= 0m || size <= 0m) { return; }
        Quantity filled = instrument.MakeQuantity(size);
        Price fillPrice = instrument.MakePrice(price);
        if (filled.Value == 0m || fillPrice.Value <= 0m) { return; }

        string tradeId = o.Str("tradeId");
        lock (_gate)
        {
            if (!_seenTrades.Add(venueOrderId.Value + ":" + tradeId))
            {
                return;
            }
        }

        bool maker = Json.Liquidity(o) == LiquiditySide.Maker;
        // The stream does not carry the fee. It is worked out from the instrument's rate here; the fill reports, which
        // come from REST, carry the venue's own figure.
        Money commission = new(price * size * (maker ? instrument.MakerFee : instrument.TakerFee), instrument.QuoteCurrency);
        GenerateOrderFilled(strategyId, marketKey, clientOrderId, venueOrderId, null, new TradeId(tradeId),
            o.Str("side") == "buy" ? OrderSide.Buy : OrderSide.Sell, order?.Type ?? (o.Str("orderType") == "market" ? OrderType.Market : OrderType.Limit),
            filled, fillPrice, instrument.QuoteCurrency, commission, maker ? LiquiditySide.Maker : LiquiditySide.Taker, ts);
    }

    /// <summary>A stop order before it triggers. Once it triggers the venue turns it into an ordinary order, reported on the order channel.</summary>
    private void HandleStopOrder(JsonElement o)
    {
        VenueOrderId venueOrderId = new(o.Str("orderId"));
        Order? order;
        lock (_gate)
        {
            // Only a stop order that is current: the cancel of one that a modification replaced is this client's own doing
            // and must not close the engine's order.
            if (_retiredStops.Contains(venueOrderId.Value))
            {
                return;
            }

            order = _stopVenueIds.TryGetValue(venueOrderId.Value, out ClientOrderId id)
                ? Services.Cache.Order(id)
                : OrderPlacedHere(o.Str("clientOid"), venueOrderId.Value);
        }

        if (order is null || order.IsClosed || !IsStopType(order.Type))
        {
            return;
        }

        UnixNanos ts = o.Has("ts") ? o.Ns("ts") : Clock.Timestamp;
        switch (o.Str("type"))
        {
            case "open" when order.Status is OrderStatus.Submitted or OrderStatus.Initialized:
                GenerateOrderAccepted(order.StrategyId, order.MarketKey, order.ClientOrderId, venueOrderId, ts);
                break;
            case "cancel":
            case "canceled":
                GenerateOrderCanceled(order.StrategyId, order.MarketKey, order.ClientOrderId, venueOrderId, ts);
                break;
            case "triggered" when !order.Events.Any(e => e is OrderTriggered or OrderFilled):
                GenerateOrderTriggered(order.StrategyId, order.MarketKey, order.ClientOrderId, venueOrderId, ts);
                break;
        }
    }

    private void HandleBalance(JsonElement b)
    {
        string relation = b.Str("relationEvent");
        if (relation.Length > 0 && !relation.StartsWith("trade.", StringComparison.Ordinal)
            && !relation.StartsWith("trade_hf.", StringComparison.Ordinal))
        {
            return;
        }

        Currency currency = Currency.FromCode(b.Str("currency"));
        decimal total = b.Dec("total");
        decimal hold = b.Dec("hold");
        List<AccountBalance> all;
        lock (_gate)
        {
            _balances[currency] = AccountBalance.Of(new Money(total, currency), new Money(Math.Clamp(hold, 0m, Math.Max(0m, total)), currency));
            all = _balances.Values.ToList();
        }

        GenerateAccountState(all, [], reported: true, b.Has("time") ? b.Ms("time") : Clock.Timestamp);
    }

    private async Task PublishAccountStateAsync(CancellationToken ct)
    {
        try
        {
            JsonElement data = await _http.GetSignedAsync("/api/v1/accounts", new Dictionary<string, string> { ["type"] = "trade" }, ct).ConfigureAwait(false);
            List<AccountBalance> all;
            lock (_gate)
            {
                _balances.Clear();
                foreach (JsonElement a in data.EnumerateArray())
                {
                    Currency currency = Currency.FromCode(a.Str("currency"));
                    decimal total = a.Dec("balance");
                    _balances[currency] = AccountBalance.Of(new Money(total, currency), new Money(Math.Clamp(a.Dec("holds"), 0m, Math.Max(0m, total)), currency));
                }

                all = _balances.Values.ToList();
            }

            GenerateAccountState(all, [], reported: true, Clock.Timestamp);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.LogError(e, "Failed to load KuCoin account state");
        }
    }

    // ----- Commands -----

    public override async Task SubmitOrderAsync(SubmitOrder command, CancellationToken ct)
    {
        Order order = command.Order;
        Instrument? instrument = _instruments.Find(order.MarketKey) ?? Services.Cache.Instrument(order.MarketKey);
        if (instrument is null)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, $"instrument {order.MarketKey} unknown to KuCoin client", Clock.Timestamp);
            return;
        }

        if (order.IsReduceOnly)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "KuCoin spot cannot enforce reduce-only orders.", Clock.Timestamp);
            return;
        }

        if (order.TimeInForce is not (TimeInForce.Gtc or TimeInForce.Gtd or TimeInForce.Ioc or TimeInForce.Fok)
            || (order.TimeInForce == TimeInForce.Gtd && (order.ExpireTime is not { } expiry || expiry <= Clock.Timestamp
                || order.Type is OrderType.Market or OrderType.MarketIfTouched or OrderType.StopMarket)))
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "Unsupported or expired KuCoin spot order lifetime.", Clock.Timestamp);
            return;
        }

        if (order.DisplayQuantity is not null)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "The KuCoin spot adapter cannot represent a display quantity.", Clock.Timestamp);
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

        bool stop = IsStopType(order.Type);
        if (order.Type is not (OrderType.Market or OrderType.Limit) && !stop)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, $"order type {order.Type} is not supported by KuCoin spot", Clock.Timestamp);
            return;
        }

        // A quote quantity - "buy 100 USDT of BTC" - carries that 100 in the same field a base quantity uses, so it is
        // only safe where the venue has a field that MEANS quote. Here that is funds, which this venue takes on a MARKET order and nowhere else. Everywhere else the number was sent as a
        // base size: "100 USDT of BTC" left as "100 BTC", about twenty-five thousand times the intended order. A venue
        // usually refuses that for want of balance, which is luck and not safety - on an instrument priced below one
        // it fills, and "100 USDT of DOGE" at 0.10 buys ten dollars' worth with nothing saying the size was not the
        // one asked for. Nothing upstream catches it: the risk engine reads the quantity as quote and approves the
        // size that was meant, while the adapter sends another.
        //
        // Refused by name, as Gate, Hyperliquid, Kraken, Bitget futures and KuCoin futures already do. Converting at a
        // price this client holds would be inventing a size the venue never agreed to fill at.
        if (order.IsQuoteQuantity && order.Type != OrderType.Market)
        {
            GenerateOrderRejected(
                order.StrategyId,
                order.MarketKey,
                order.ClientOrderId,
                $"KuCoin takes an order sized in the quote currency only on a MARKET order, and this is a {order.Type}. "
                + "Size it in the base currency, or send it as a market order.",
                Clock.Timestamp);
            return;
        }

        Dictionary<string, object> body = Body(order, instrument, order.ClientOrderId.Value, order.Quantity, order.Price, order.TriggerPrice);
        string path = stop ? "/api/v1/stop-order" : "/api/v1/hf/orders";
        GenerateOrderSubmitted(order.StrategyId, order.MarketKey, order.ClientOrderId, Clock.Timestamp);
        try
        {
            JsonElement data = await _http.PostSignedAsync(path, body, ct).ConfigureAwait(false);
            if (stop && data.Str("orderId") is { Length: > 0 } stopId)
            {
                // A stop order's stream messages name the venue id only, so the id is learnt here, from the answer.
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

    private static bool IsStopType(OrderType type) => type is OrderType.StopMarket or OrderType.StopLimit or OrderType.MarketIfTouched or OrderType.LimitIfTouched;

    /// <summary>The request body of an order; quantity, price and trigger are passed in so that a replacement can differ from the order it replaces.</summary>
    private Dictionary<string, object> Body(Order order, Instrument instrument, string clientOid, Quantity quantity, Price? price, Price? trigger)
    {
        Dictionary<string, object> body = new()
        {
            ["clientOid"] = clientOid,
            ["symbol"] = instrument.RawSymbol.Value,
            ["side"] = order.IsBuy ? "buy" : "sell",
        };

        bool limit = order.Type is OrderType.Limit or OrderType.StopLimit or OrderType.LimitIfTouched;
        body["type"] = limit ? "limit" : "market";
        if (limit)
        {
            body["price"] = Json.Fmt(price!.Value.Value);
            body["size"] = Json.Fmt(quantity.Value);
            switch (order.TimeInForce)
            {
                case TimeInForce.Ioc:
                    body["timeInForce"] = "IOC";
                    break;
                case TimeInForce.Fok:
                    body["timeInForce"] = "FOK";
                    break;
                case TimeInForce.Gtd when order.ExpireTime is { } expire:
                    body["timeInForce"] = "GTT";
                    body["cancelAfter"] = Math.Max(1, (expire.Value - Clock.Timestamp.Value) / UnixNanos.NanosPerSecond);
                    break;
                default:
                    body["timeInForce"] = "GTC";
                    break;
            }

            if (order.IsPostOnly && order.TimeInForce is not (TimeInForce.Ioc or TimeInForce.Fok))
            {
                body["postOnly"] = true;
            }
        }
        else if (order.IsQuoteQuantity)
        {
            body["funds"] = Json.Fmt(quantity.Value);
        }
        else
        {
            body["size"] = Json.Fmt(quantity.Value);
        }

        if (IsStopType(order.Type))
        {
            // "loss" triggers when the price falls to the stop price, "entry" when it rises to it.
            bool protective = order.Type is OrderType.StopMarket or OrderType.StopLimit;
            bool rises = protective ? order.IsBuy : order.IsSell;
            body["stop"] = rises ? "entry" : "loss";
            body["stopPrice"] = Json.Fmt(trigger!.Value.Value);
        }

        return body;
    }

    /// <summary>The client id the venue knows the order by: the engine's own, or the one a replacement was placed under.</summary>
    private string VenueOid(ClientOrderId id)
    {
        lock (_gate)
        {
            return _venueOids.GetValueOrDefault(id, id.Value);
        }
    }

    private ClientOrderId EngineId(string clientOid)
    {
        lock (_gate)
        {
            return _engineIds.TryGetValue(clientOid, out ClientOrderId id) ? id : new ClientOrderId(clientOid);
        }
    }

    /// <summary>"-r1", "-r2", ... after the engine's id, shortened where needed to stay within the venue's 40 characters.</summary>
    private string NextOid(ClientOrderId id)
    {
        lock (_gate)
        {
            int n = _replacements[id] = _replacements.GetValueOrDefault(id) + 1;
            string suffix = "-r" + n.ToString(CultureInfo.InvariantCulture);
            string stem = id.Value.Length + suffix.Length > KucoinVenue.MaxClientOrderIdLength
                ? id.Value[..(KucoinVenue.MaxClientOrderIdLength - suffix.Length)]
                : id.Value;
            return stem + suffix;
        }
    }

    /// <summary>True while the order is a stop order the venue has not triggered yet: it is then in the stop order list, not among the plain orders.</summary>
    private bool IsUntriggeredStop(ClientOrderId id) =>
        Services.Cache.Order(id) is { } order && IsStopType(order.Type)
        && order.Status is not (OrderStatus.Triggered or OrderStatus.PartiallyFilled)
        && !order.Events.Any(e => e is OrderTriggered or OrderFilled);

    public override async Task ModifyOrderAsync(ModifyOrder command, CancellationToken ct)
    {
        if (command.Quantity is null && command.Price is null && command.TriggerPrice is null)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                "No KuCoin order terms supplied to amend.", Clock.Timestamp);
            return;
        }

        if (IsUntriggeredStop(command.ClientOrderId))
        {
            await ReplaceStopAsync(command, ct).ConfigureAwait(false);
            return;
        }

        if (command.TriggerPrice is not null)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, "the order has no trigger price left to change: it has triggered or never had one", Clock.Timestamp);
            return;
        }

        Dictionary<string, object> body = new() { ["symbol"] = KucoinVenue.ToRawSymbol(command.MarketKey) };
        if (RegularId(command.ClientOrderId, command.VenueOrderId) is { } known) { body["orderId"] = known.Value; }
        else { body["clientOid"] = VenueOid(command.ClientOrderId); }
        if (command.Price is { } price)
        {
            body["newPrice"] = Json.Fmt(price.Value);
        }

        if (command.Quantity is { } quantity)
        {
            body["newSize"] = Json.Fmt(quantity.Value);
        }

        GenerateOrderPendingUpdate(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, Clock.Timestamp);
        try
        {
            await _http.PostSignedAsync("/api/v1/hf/orders/alter", body, ct).ConfigureAwait(false);
        }
        catch (KucoinApiException e)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, e.Msg.Length > 0 ? e.Msg : e.Message, Clock.Timestamp);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, e.Message, Clock.Timestamp);
        }
    }

    /// <summary>
    /// The venue has no way to change a stop order, so a change is a cancel and a new stop order. Between the two the
    /// position has no stop at the venue, for the length of one request. If the venue refuses the new one, the old one is
    /// placed again; if that fails too the order is reported cancelled, because that is then the truth, and an error says
    /// that the position is unprotected.
    /// </summary>
    private async Task ReplaceStopAsync(ModifyOrder command, CancellationToken ct)
    {
        Order order = Services.Cache.Order(command.ClientOrderId)!;
        if ((command.Price is not null && order.Type is (OrderType.StopMarket or OrderType.MarketIfTouched))
            || (order.TimeInForce == TimeInForce.Gtd && order.ExpireTime is { } expiry && expiry <= Clock.Timestamp))
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                "The proposed amendment cannot be represented on this KuCoin stop.", Clock.Timestamp);
            return;
        }

        Instrument? instrument = _instruments.Find(order.MarketKey) ?? Services.Cache.Instrument(order.MarketKey);
        if (instrument is null)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, $"instrument {order.MarketKey} unknown to KuCoin client", Clock.Timestamp);
            return;
        }

        GenerateOrderPendingUpdate(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, Clock.Timestamp);
        List<string> oldVenueIds;
        lock (_gate)
        {
            // Forgotten before the cancel goes out: the stream's "cancel" for it is this client's own doing.
            oldVenueIds = _stopVenueIds.Where(kv => kv.Value == command.ClientOrderId).Select(kv => kv.Key).ToList();
            if (oldVenueIds.Count == 0 && order.VenueOrderId is { } restored)
            {
                oldVenueIds.Add(restored.Value);
            }

            foreach (string id in oldVenueIds)
            {
                _retiredStops.Add(id);
                _stopVenueIds.Remove(id);
            }
        }

        try
        {

            await _http.DeleteSignedAsync("/api/v1/stop-order/cancelOrderByClientOid", new Dictionary<string, string> { ["symbol"] = instrument.RawSymbol.Value, ["clientOid"] = VenueOid(command.ClientOrderId) }, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            lock (_gate)
            {
                foreach (string id in oldVenueIds)
                {
                    _retiredStops.Remove(id);
                    _stopVenueIds[id] = command.ClientOrderId;
                }
            }

            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, "the stop order could not be cancelled to be replaced: " + Reason(e), Clock.Timestamp);
            return;
        }

        Quantity quantity = command.Quantity ?? order.Quantity;
        Price? price = command.Price ?? order.Price;
        Price? trigger = command.TriggerPrice ?? order.TriggerPrice;
        try
        {
            VenueOrderId placed = await PlaceStopAsync(order, instrument, quantity, price, trigger, ct).ConfigureAwait(false);
            GenerateOrderUpdated(command.StrategyId, command.MarketKey, command.ClientOrderId, placed, quantity, price, trigger, Clock.Timestamp);
            return;
        }
        catch (Exception refused) when (refused is not OperationCanceledException)
        {
            try
            {
                VenueOrderId restored = await PlaceStopAsync(order, instrument, order.Quantity, order.Price, order.TriggerPrice, ct).ConfigureAwait(false);
                GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, restored, $"the venue refused the new stop order ({Reason(refused)}); the previous one was placed again", Clock.Timestamp);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Log.LogCritical(e, "KuCoin: stop order {ClientOrderId} on {MarketKey} was cancelled to be replaced, the venue refused the replacement ({Refusal}) and the previous stop could not be placed again. THE POSITION HAS NO STOP AT THE VENUE.", command.ClientOrderId, command.MarketKey, Reason(refused));
                GenerateOrderCanceled(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, Clock.Timestamp);
            }
        }
    }

    private async Task<VenueOrderId> PlaceStopAsync(Order order, Instrument instrument, Quantity quantity, Price? price, Price? trigger, CancellationToken ct)
    {
        string clientOid = NextOid(order.ClientOrderId);
        lock (_gate)
        {
            // Known before the request goes out: the stream may name the new order before the answer arrives.
            _engineIds[clientOid] = order.ClientOrderId;
        }

        JsonElement data = await _http.PostSignedAsync("/api/v1/stop-order", Body(order, instrument, clientOid, quantity, price, trigger), ct).ConfigureAwait(false);
        string stopId = data.Str("orderId");
        lock (_gate)
        {
            _venueOids[order.ClientOrderId] = clientOid;
            _stopVenueIds[stopId] = order.ClientOrderId;
        }

        return new VenueOrderId(stopId);
    }

    private static string Reason(Exception e) => e is KucoinApiException { Msg.Length: > 0 } api ? api.Msg : e.Message;

    public override Task CancelAllOrdersAsync(CancelAllOrders command, CancellationToken ct)
        => base.CancelAllOrdersAsync(command, ct);

    private VenueOrderId? RegularId(ClientOrderId? client, VenueOrderId? supplied)
    {
        Order? order = client is { } id ? Services.Cache.Order(id) : null;
        // A triggered stop's venue ID may still identify its old conditional parent.
        if (order is not null && IsStopType(order.Type)) { return null; }
        return supplied ?? order?.VenueOrderId;
    }

    private string? RegularPath(ClientOrderId? client, VenueOrderId? supplied) =>
        RegularId(client, supplied) is { } venue ? "/api/v1/hf/orders/" + Uri.EscapeDataString(venue.Value)
            : client is { } id ? "/api/v1/hf/orders/client-order/" + Uri.EscapeDataString(VenueOid(id))
            : null;

    public override async Task CancelOrderAsync(CancelOrder command, CancellationToken ct)
    {
        GenerateOrderPendingCancel(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, Clock.Timestamp);
        try
        {
            Dictionary<string, string> symbol = new() { ["symbol"] = KucoinVenue.ToRawSymbol(command.MarketKey) };
            if (IsUntriggeredStop(command.ClientOrderId))
            {
                symbol["clientOid"] = VenueOid(command.ClientOrderId);
                await _http.DeleteSignedAsync("/api/v1/stop-order/cancelOrderByClientOid", symbol, ct).ConfigureAwait(false);
            }
            else
            {
                await _http.DeleteSignedAsync(RegularPath(command.ClientOrderId, command.VenueOrderId)!, symbol, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                "KuCoin cancel outcome unconfirmed. Reconcile before retrying.", Clock.Timestamp);
            if (ct.IsCancellationRequested) { throw; }
        }
        catch (KucoinApiException e)
        {
            GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, e.Msg.Length > 0 ? e.Msg : e.Message, Clock.Timestamp);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, e.Message, Clock.Timestamp);
        }
    }

    // ----- Reports -----

    public override async Task<ExecutionMassStatus?> GenerateMassStatusAsync(UnixNanos? since, CancellationToken ct)
    {
        var candidates = WorkingSpotOrders();
        List<OrderStatusReport> orders = [.. await GenerateOrderStatusReportsAsync(null, since, null, openOnly: true, ct).ConfigureAwait(false)];
        HashSet<ClientOrderId> reported = [.. orders.Where(o => o.ClientOrderId.HasValue).Select(o => o.ClientOrderId!.Value)];
        foreach (var order in candidates)
        {
            if (!reported.Contains(order.ClientOrderId)
                && await GenerateOrderStatusReportAsync(order.MarketKey, order.ClientOrderId, order.VenueOrderId, ct).ConfigureAwait(false) is { } detail)
            {
                orders.Add(detail);
            }
        }

        IReadOnlyList<FillReport> fills = await CollectFillsAsync(null, null, since, null, candidates, ct).ConfigureAwait(false);
        return new ExecutionMassStatus(ClientId, AccountId, Venue, orders, fills, [], Clock.Timestamp, Guid.NewGuid());
    }

    public override async Task<OrderStatusReport?> GenerateOrderStatusReportAsync(MarketKey marketKey, ClientOrderId? clientOrderId, VenueOrderId? venueOrderId, CancellationToken ct)
    {
        Dictionary<string, string> symbol = new() { ["symbol"] = KucoinVenue.ToRawSymbol(marketKey) };
        string? path = RegularPath(clientOrderId, venueOrderId);
        if (path is null)
        {
            return null;
        }

        try
        {
            string? stopOid = clientOrderId is { } stopId && IsUntriggeredStop(stopId) ? VenueOid(stopId) : null;
            if (stopOid is not null)
            {
                symbol["clientOid"] = stopOid;
                JsonElement stops = await _http.GetSignedAsync("/api/v1/stop-order/queryOrderByClientOid", symbol, ct).ConfigureAwait(false);
                if (stops.ValueKind != JsonValueKind.Array) { return null; }
                foreach (JsonElement stop in stops.EnumerateArray())
                {
                    if (stop.Str("clientOid") == stopOid)
                    {
                        return ParseCurrentOrder(stop, stopOrder: true);
                    }
                }

                // A trigger during a disconnect moves the order off the stop list. Only a successful
                // empty lookup permits a second read, never a speculative second cancellation.
                if (stops.GetArrayLength() != 0) { return null; }
                symbol.Remove("clientOid");
            }

            JsonElement o = await _http.GetSignedAsync(path, symbol, ct).ConfigureAwait(false);
            if (o.ValueKind != JsonValueKind.Object || ParseCurrentOrder(o) is not { } report || report.MarketKey != marketKey) { return null; }
            if (stopOid is not null && (o.Str("clientOid") != stopOid || report.ClientOrderId != clientOrderId)) { return null; }
            if (RegularId(clientOrderId, venueOrderId) is { } expected)
            {
                return expected == report.VenueOrderId ? report : null;
            }

            return report.ClientOrderId is null || report.ClientOrderId == clientOrderId ? report : null;
        }
        catch (KucoinApiException)
        {
            return null;
        }
    }

    public override async Task<IReadOnlyList<OrderStatusReport>> GenerateOrderStatusReportsAsync(MarketKey? marketKey, UnixNanos? start, UnixNanos? end, bool openOnly, CancellationToken ct)
    {
        if (start > end) { return []; }
        Dictionary<(MarketKey, VenueOrderId), OrderStatusReport> reports = [];
        Dictionary<ClientOrderId, VenueOrderId> regularChildren = [];
        void Include(JsonElement row, bool stop = false, bool history = false)
        {
            var report = history ? ParseOrder(row) : ParseCurrentOrder(row, stop);
            if (report is null || (marketKey.HasValue && report.MarketKey != marketKey)) { return; }
            if (!history && report.IsOpen && report.ClientOrderId is { } client &&
                Services.Cache.Order(client) is { } order && IsStopType(order.Type))
            {
                // Active and conditional lists are read separately. Never let page order decide
                // which of two conflicting orders receives an amendment or cancellation.
                if (regularChildren.TryGetValue(client, out var previous))
                {
                    if (stop && report.OrderStatus == OrderStatus.Triggered) { return; }
                    if (stop || previous != report.VenueOrderId)
                    {
                        throw new InvalidOperationException($"Conflicting KuCoin Spot orders for {client}. Reconciliation must be retried.");
                    }
                }

                if (!stop) { regularChildren[client] = report.VenueOrderId; }
            }

            if ((openOnly && !report.IsOpen) || report.TsLast < start || report.TsLast > end) { return; }
            reports[(report.MarketKey, report.VenueOrderId)] = report;
        }

        var symbols = await SymbolsAsync(marketKey, ct).ConfigureAwait(false);
        foreach (string symbol in symbols)
        {
            JsonElement data = await _http.GetSignedAsync("/api/v1/hf/orders/active", new Dictionary<string, string> { ["symbol"] = symbol }, ct).ConfigureAwait(false);
            if (data.ValueKind != JsonValueKind.Array) { continue; }
            foreach (JsonElement row in data.EnumerateArray()) { Include(row); }
        }

        if (!openOnly)
        {
            // An account can have completed orders on a symbol with no current activity.
            IEnumerable<string> known = marketKey.HasValue ? [] : Services.Cache.Orders(Venue)
                .Where(o => Services.Cache.Instrument(o.MarketKey)?.InstrumentClass == InstrumentClass.Spot)
                .Select(o => KucoinVenue.ToRawSymbol(o.MarketKey));
            foreach (string symbol in symbols.Concat(known).Distinct(StringComparer.Ordinal))
            {
                Dictionary<string, string> q = new() { ["symbol"] = symbol, ["limit"] = "100" };
                if (start.HasValue) { q["startAt"] = start.Value.ToMilliseconds().ToString(CultureInfo.InvariantCulture); }
                if (end.HasValue) { q["endAt"] = end.Value.ToMilliseconds().ToString(CultureInfo.InvariantCulture); }
                await foreach (var row in HistoryRows("/api/v1/hf/orders/done", q, ct).ConfigureAwait(false)) { Include(row, history: true); }
            }
        }

        Dictionary<string, string> stopQuery = new() { ["pageSize"] = "500" };
        if (marketKey is { } id) { stopQuery["symbol"] = KucoinVenue.ToRawSymbol(id); }
        for (int page = 1; ; page++)
        {
            stopQuery["currentPage"] = page.ToString(CultureInfo.InvariantCulture);
            JsonElement stops = await _http.GetSignedAsync("/api/v1/stop-order", stopQuery, ct).ConfigureAwait(false);
            if (stops.ValueKind != JsonValueKind.Object || !stops.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array) { break; }
            if ((stops.Has("currentPage") && stops.Long("currentPage") != page) || page > 10_000)
            {
                throw new InvalidOperationException("KuCoin returned an unexpected stop-order page.");
            }

            foreach (JsonElement row in items.EnumerateArray()) { Include(row, stop: true); }
            if (page >= stops.Long("totalPage")) { break; }
        }

        return [.. reports.Values];
    }

    /// <summary>The venue lists open orders and fills one symbol at a time; without a symbol it is asked which symbols have open orders.</summary>
    private async Task<IReadOnlyList<string>> SymbolsAsync(MarketKey? marketKey, CancellationToken ct)
    {
        if (marketKey is { } id)
        {
            return [KucoinVenue.ToRawSymbol(id)];
        }

        JsonElement data = await _http.GetSignedAsync("/api/v1/hf/orders/active/symbols", null, ct).ConfigureAwait(false);
        return data.ValueKind == JsonValueKind.Object && data.TryGetProperty("symbols", out JsonElement symbols) && symbols.ValueKind == JsonValueKind.Array
            ? symbols.EnumerateArray().Select(s => s.GetString() ?? string.Empty).Where(s => s.Length > 0).ToList()
            : [];
    }

    private OrderStatusReport? ParseCurrentOrder(JsonElement row, bool stopOrder = false)
    {
        var report = ParseOrder(row, stopOrder);
        if (report?.ClientOrderId is not { } id || Services.Cache.Order(id) is not { } cached || !IsStopType(cached.Type))
        {
            return report;
        }

        // The adapter retains old aliases for history. Only the current generation can
        // identify a working child. A parent venue ID alone cannot prove ownership.
        string venueId = report.VenueOrderId.Value;
        lock (_gate)
        {
            if (_venueOids.GetValueOrDefault(id, id.Value) != row.Str("clientOid") || _retiredStops.Contains(venueId)
                || (_stopVenueIds.TryGetValue(venueId, out var owner) && owner != id)) { return null; }
        }

        if (cached.MarketKey != report.MarketKey || (cached.AccountId is { } account && account != AccountId)
            || row.Str("side") != (cached.IsBuy ? "buy" : "sell")
            || (Services.Cache.OrderForVenueId(report.VenueOrderId) is { } other && other.ClientOrderId != id)) { return null; }

        // A resting regular order proves the trigger even before its first fill. Let
        // the coordinator record it only if the host accepts the completed snapshot.
        if (!stopOrder && report.OrderStatus == OrderStatus.Accepted && row.Bool("active")
            && cached.Status is OrderStatus.Accepted or OrderStatus.Triggered)
        {
            string kind = cached.Type is OrderType.StopLimit or OrderType.LimitIfTouched ? "limit" : "market";
            if (row.Str("type") != kind) { return null; }
            return report with { OrderStatus = OrderStatus.Triggered };
        }

        return report;
    }

    private OrderStatusReport? ParseOrder(JsonElement o, bool stopOrder = false)
    {
        MarketKey marketKey = KucoinVenue.ToMarketKey(o.Str("symbol"));
        Instrument? instrument = _instruments.Find(marketKey) ?? Services.Cache.Instrument(marketKey);
        if (instrument is null)
        {
            return null;
        }

        string clientOid = o.Str("clientOid");
        bool limit = o.Str("type") == "limit";
        decimal price = o.Dec("price");
        decimal trigger = o.Dec("stopPrice");
        decimal size = o.Dec("size");
        decimal filled = o.Dec("dealSize");
        decimal dealFunds = o.Dec("dealFunds");
        bool touched = (o.Str("side"), o.Str("stop")) is ("sell", "entry") or ("buy", "loss");
        OrderType type = (stopOrder || trigger > 0m, limit) switch
        {
            (true, true) when touched => OrderType.LimitIfTouched,
            (true, false) when touched => OrderType.MarketIfTouched,
            (true, true) => OrderType.StopLimit,
            (true, false) => OrderType.StopMarket,
            (false, true) => OrderType.Limit,
            _ => OrderType.Market,
        };
        if (size == 0m && filled > 0m && type == OrderType.Market && o.Has("active") && !o.Bool("active") && !o.Bool("cancelExist"))
        {
            size = filled;
        }

        OrderStatus status = stopOrder ? o.Str("status") switch
        {
            "TRIGGERED" => OrderStatus.Triggered,
            "CANCELED" or "CANCELLED" => OrderStatus.Canceled,
            _ => OrderStatus.Accepted,
        }
            : o.Has("active") && !o.Bool("active") ? (filled >= size && size > 0m ? OrderStatus.Filled : OrderStatus.Canceled)
            : filled > 0m ? OrderStatus.PartiallyFilled
            : OrderStatus.Accepted;
        // A stop order's orderTime is in nanoseconds; plain orders give createdAt in milliseconds.
        UnixNanos? placement = o.Has("createdAt") ? o.Ms("createdAt") : o.Has("orderTime") ? o.Ns("orderTime") : null;
        UnixNanos created = placement ?? Clock.Timestamp;
        UnixNanos updated = o.Has("lastUpdatedAt") ? o.Ms("lastUpdatedAt") : created;
        // cancelAfter is relative to placement. Never renew a resting order from a later update or recovery time.
        TimeInForce tif = MapTif(o.Str("timeInForce"));
        UnixNanos? expiry = tif == TimeInForce.Gtd && placement is { Value: > 0 } placed
            && long.TryParse(o.Str("cancelAfter"), NumberStyles.None, CultureInfo.InvariantCulture, out long seconds)
            && seconds > 0 && seconds <= (long.MaxValue - placed.Value) / UnixNanos.NanosPerSecond
            ? placed.AddNanos(seconds * UnixNanos.NanosPerSecond)
            : null;
        return new OrderStatusReport(AccountId, marketKey, clientOid.Length == 0 ? null : EngineId(clientOid), new VenueOrderId(o.Str("id")),
            o.Str("side") == "buy" ? OrderSide.Buy : OrderSide.Sell, type, tif, status,
            instrument.MakeQuantity(size), instrument.MakeQuantity(filled), created, updated, Clock.Timestamp, Guid.NewGuid(),
            limit && price > 0m ? instrument.MakePrice(price) : null, trigger > 0m ? instrument.MakePrice(trigger) : null, TriggerType.Default, null, TrailingOffsetType.Price, null,
            filled > 0m && dealFunds > 0m ? dealFunds / filled : null, o.Bool("postOnly"), false, expiry, null, ContingencyType.None, null);
    }

    private List<Order> WorkingSpotOrders() =>
        [.. Services.Cache.Orders(Venue).Where(o => (o.IsOpen || o.IsInflight)
            && (_instruments.Find(o.MarketKey) ?? Services.Cache.Instrument(o.MarketKey))?.InstrumentClass == InstrumentClass.Spot)];

    public override Task<IReadOnlyList<FillReport>> GenerateFillReportsAsync(MarketKey? marketKey, VenueOrderId? venueOrderId, UnixNanos? start, UnixNanos? end, CancellationToken ct) =>
        CollectFillsAsync(marketKey, venueOrderId, start, end, marketKey is null ? WorkingSpotOrders() : [], ct);

    private async Task<IReadOnlyList<FillReport>> CollectFillsAsync(
        MarketKey? marketKey, VenueOrderId? venueOrderId, UnixNanos? start, UnixNanos? end, List<Order> candidates, CancellationToken ct)
    {
        List<FillReport> fills = [];
        HashSet<(string Symbol, string Order, string Trade)> seen = [];
        var symbols = await SymbolsAsync(marketKey, ct).ConfigureAwait(false);
        foreach (string symbol in symbols.Concat(candidates.Select(o => KucoinVenue.ToRawSymbol(o.MarketKey))).Distinct(StringComparer.Ordinal))
        {
            Dictionary<string, string> q = new() { ["symbol"] = symbol, ["limit"] = "100" };
            if (venueOrderId is { } v)
            {
                q["orderId"] = v.Value;
            }

            if (start is { } s)
            {
                q["startAt"] = s.ToMilliseconds().ToString(CultureInfo.InvariantCulture);
            }

            if (end is { } e)
            {
                q["endAt"] = e.ToMilliseconds().ToString(CultureInfo.InvariantCulture);
            }

            await foreach (JsonElement x in HistoryRows("/api/v1/hf/fills", q, ct).ConfigureAwait(false))
            {
                MarketKey fillInstrument = KucoinVenue.ToMarketKey(x.Str("symbol"));
                Instrument? instrument = _instruments.Find(fillInstrument) ?? Services.Cache.Instrument(fillInstrument);
                if (instrument is null)
                {
                    continue;
                }

                UnixNanos time = x.Ms("createdAt");
                if (time < start || time > end) { continue; }
                decimal size = x.Dec("size");
                decimal price = x.Dec("price");
                if (size <= 0m || price <= 0m || !seen.Add((symbol, x.Str("orderId"), x.Str("tradeId")))) { continue; }
                Currency feeCurrency = x.Str("feeCurrency").Length > 0 ? Currency.FromCode(x.Str("feeCurrency")) : instrument.QuoteCurrency;
                fills.Add(new FillReport(AccountId, fillInstrument, new VenueOrderId(x.Str("orderId")), new TradeId(x.Str("tradeId")), x.Str("side") == "buy" ? OrderSide.Buy : OrderSide.Sell,
                    instrument.MakeQuantity(size), instrument.MakePrice(price), new Money(x.Dec("fee"), feeCurrency),
                    Json.Liquidity(x), time, Clock.Timestamp, Guid.NewGuid(), null));
            }
        }

        return fills;
    }

    private async IAsyncEnumerable<JsonElement> HistoryRows(string path,
        Dictionary<string, string> query, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        HashSet<string> cursors = new(StringComparer.Ordinal);
        HashSet<string> seen = new(StringComparer.Ordinal);
        while (true)
        {
            JsonElement data = await _http.GetSignedAsync(path, query, ct).ConfigureAwait(false);
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("items", out JsonElement items) || items.ValueKind != JsonValueKind.Array)
            {
                yield break;
            }

            foreach (JsonElement row in items.EnumerateArray())
            {
                // Fill identities are reserved only after validating their price and size.
                if (path == "/api/v1/hf/fills" || seen.Add(row.Str("id")))
                {
                    yield return row;
                }
            }

            if (items.GetArrayLength() < 100)
            {
                yield break;
            }

            string cursor = data.Str("lastId");
            if (cursor.Length == 0 || !cursors.Add(cursor))
            {
                throw new InvalidOperationException("KuCoin returned a full history page without an advancing cursor.");
            }

            query["lastId"] = cursor;
        }
    }

    /// <summary>A spot account holds balances, not positions.</summary>
    public override Task<IReadOnlyList<PositionStatusReport>> GeneratePositionStatusReportsAsync(MarketKey? marketKey, UnixNanos? start, UnixNanos? end, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PositionStatusReport>>([]);

    private static TimeInForce MapTif(string tif) => tif switch
    {
        "IOC" => TimeInForce.Ioc,
        "FOK" => TimeInForce.Fok,
        "GTT" => TimeInForce.Gtd,
        _ => TimeInForce.Gtc,
    };
}

public sealed class KucoinExecutionClientFactory : IExecutionClientFactory
{
    public string Name => "KUCOIN";

    public Type ConfigType => typeof(KucoinExecutionClientConfig);

    /// <summary>
    /// One factory name for the venue and two clients behind it, chosen by the configuration exactly as the data
    /// clients are - so nothing configuring KUCOIN has to know the venue has two markets.
    /// </summary>
    public IExecutionClient Create(ClientId clientId, ExecutionClientConfig config, TradingRuntimeServices services)
    {
        KucoinExecutionClientConfig kucoin = (KucoinExecutionClientConfig)config;
        return kucoin.ProductType == KucoinProductType.Futures
            ? new KucoinFuturesExecutionClient(clientId, kucoin, services)
            : new KucoinExecutionClient(clientId, kucoin, services);
    }
}

public sealed class KucoinPlugin : Core.Plugins.IPlugin, Core.Adapters.IVenuePlugin
{
    public string Id => "bytex.kucoin";

    /// <summary>
    /// KuCoin as two markets that share a key and nothing else. They answer on different hosts, spell their symbols
    /// differently, order their candle rows differently and denominate an order differently, which is why none of it
    /// is stated for "KuCoin". Its key has three parts where the others have two - the passphrase is chosen when the
    /// key is made and cannot be recovered - and a host that assumed two would have nowhere to put it.
    /// </summary>
    public Core.Adapters.VenueDescriptor Describe() => new()
    {
        Venue = KucoinVenue.Venue,
        DisplayName = "KuCoin",

        // KuCoin's programme is not one this adapter carries an id for yet.
        // This venue was declared as having no programme, and that was wrong. It runs two broker tiers with
        // rebate management, and its mechanism is a signed partner credential on every REST request - an id, a
        // broker name, and a signature over the timestamp, the id and the API key made with a second secret the
        // programme issues, on every request and not only on the ones that place orders.
        //
        // So nothing here can carry it: the configured id is one string, this needs three values and a key the
        // programme has not issued. Declared as a rebate going unclaimed rather than as a venue with nothing to
        // claim, because those are the same to the adapter and opposite to whoever decides which programmes to
        // join.
        BrokerTag = Core.Adapters.BrokerTag.None,
        BrokerProgramme = Core.Adapters.BrokerProgramme.NotCarried,
        Families =
        [
            new Core.Adapters.VenueFamily
            {
                Name = "spot",
                InstrumentClasses = [InstrumentClass.Spot],
                PaysFunding = false,
                Collateral = VenueCollateral.None,
                HttpBase = KucoinVenue.DefaultHttpBase,

                // None: KuCoin answers a REST call with the address to connect to and a token that expires, so
                // the socket is somewhere different each time and there is no base for a host to hold or override.
                WsBase = null,
                Key = KucoinKey,
                Config = new Dictionary<string, string> { ["productType"] = nameof(KucoinProductType.Spot) },
                IgnoredConfig = ["accountType"],
                DefaultFees = new Core.Adapters.VenueFees(0.001m, 0.001m),
                Capabilities = new Core.Adapters.VenueCapabilities
                {
                    LoadOneInstrument = true,
                    ListInstruments = true,
                    BarHistory = true,

                    // Spot pays no funding, so there is none to fetch.
                    FundingHistory = false,
                    MarketData = true,
                    Execution = true,

                    // Plain orders through hf/orders/alter; a stop is cancelled and replaced, which this adapter
                    // does for the caller, so an amend is honoured either way.
                    AmendOrders = true,
                },
            },
            new Core.Adapters.VenueFamily
            {
                Name = "futures",

                // Perpetuals and nothing else, which is a fact about the venue rather than a limit of the adapter:
                // KuCoin's only dated contracts are inverse, coin-margined ones, and inverse contracts are not
                // offered here because a quantity of one cannot be expressed in base currency without a price.
                InstrumentClasses = [InstrumentClass.Swap],
                PaysFunding = true,
                Collateral = VenueCollateral.Quote,
                HttpBase = KucoinFuturesVenue.DefaultHttpBase,

                // As spot: the venue answers a REST call with the address and a token, per connection.
                WsBase = null,
                Key = KucoinKey,
                Config = new Dictionary<string, string> { ["productType"] = nameof(KucoinProductType.Futures) },
                IgnoredConfig = ["accountType"],
                DefaultFees = new Core.Adapters.VenueFees(0.0002m, 0.0006m),
                Capabilities = new Core.Adapters.VenueCapabilities
                {
                    LoadOneInstrument = true,
                    ListInstruments = true,
                    BarHistory = true,
                    FundingHistory = true,
                    MarketData = true,
                    Execution = true,

                    // FALSE, and the reason this is declared at all. This market cannot change an order once it is
                    // placed - not plain orders, which spot can amend, and not stops. A strategy that resizes a
                    // protective order has to be told before it tries, not after a position has grown past the stop
                    // guarding it.
                    AmendOrders = false,
                },
            },
        ],
    };

    /// <summary>The same three parts and the same version on both markets: one KuCoin key, two sets of permissions.</summary>
    private static Core.Adapters.VenueKey KucoinKey => new()
    {
        Parts =
        [
            new Core.Adapters.VenueKeyPart("API key", KucoinVenue.EnvApiKey, Secret: false),
            new Core.Adapters.VenueKeyPart("API secret", KucoinVenue.EnvApiSecret, Secret: true),
            new Core.Adapters.VenueKeyPart("passphrase", KucoinVenue.EnvApiPassphrase, Secret: true),

            // Not a secret and not required - it defaults to 3 - but part of the key all the same: a right
            // passphrase signed as the wrong version is rejected, and a host that never offers the field leaves a
            // user with a key that looks correct and does not work.
            new Core.Adapters.VenueKeyPart(
                "API key version", KucoinVenue.EnvApiKeyVersion, Secret: false, Required: false),
        ],
    };

    public string Version => typeof(KucoinPlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(Core.Plugins.IPluginRegistry registry)
    {
        registry.AddDataClientFactory(new KucoinDataClientFactory());
        registry.AddExecutionClientFactory(new KucoinExecutionClientFactory());
    }
}
