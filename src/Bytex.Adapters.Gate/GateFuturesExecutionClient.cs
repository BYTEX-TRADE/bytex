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

namespace Bytex.Adapters.Gate;

/// <summary>
/// Order routing and execution reporting for Gate's USDT-settled perpetual contracts.
/// <para>
/// Four things this market requires that spot does not, and all four are hidden here.
/// </para>
/// <para>
/// Sizes cross in CONTRACTS, and the size is SIGNED - a positive size is a buy and a negative one a sell. There is
/// no side field on a futures order at all, so the sign is the side; sending an unsigned size would buy where a
/// strategy meant to sell, which the venue would accept.
/// </para>
/// <para>
/// A market order is a limit order at a price of zero with immediate-or-cancel. The venue has no market type.
/// </para>
/// <para>
/// Leverage is account state, per CONTRACT, and an order carrying one is ignored - so the configured figure is set at
/// the venue before anything trades, as it is on Binance and Bybit. What is this venue's own is that a contract can
/// hold two positions at once in dual mode and the leverage still belongs to the contract rather than to a side:
/// the venue's own announcement of two-side mode says the leverage and the risk limit apply to both positions. So
/// one call per contract sets both legs and there is nothing per-side to set.
/// </para>
/// <para>
/// And this account holds positions, where a spot account holds only balances.
/// </para>
/// </summary>
public class GateFuturesExecutionClient : ExecutionClientBase
{
    private readonly GateExecutionClientConfig _config;
    private readonly GateHttp _http;
    private readonly InstrumentProviderBase _instruments;
    private readonly HashSet<(MarketKey Market, string Order, string Trade)> _seenTrades = new();
    private readonly Dictionary<Currency, AccountBalance> _balances = new();
    private readonly object _gate = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Order, TaskCompletionSource<VenueOrderId?>> _deliveryIds = new();
    private readonly Dictionary<MarketKey, decimal> _appliedLeverages = new();

    private IReadOnlyDictionary<MarketKey, decimal> AppliedLeverages()
    {
        lock (_gate) { return new Dictionary<MarketKey, decimal>(_appliedLeverages); }
    }
    private WebSocketClient? _ws;

    public GateFuturesExecutionClient(ClientId clientId, GateExecutionClientConfig config, TradingRuntimeServices services)
        : this(clientId, config, services, GateProductType.Futures)
    {
    }

    /// <summary>
    /// Builds the client for one of the venue's two derivative markets. The product is a constructor argument so a
    /// delivery client cannot be handed a perpetual configuration and send orders to the wrong market.
    /// </summary>
    protected GateFuturesExecutionClient(ClientId clientId, GateExecutionClientConfig config, TradingRuntimeServices services, GateProductType product)
        : base(
            clientId,
            GateVenue.Venue,
            new AccountId($"{GateVenue.Venue}-{product.ToString().ToUpperInvariant()}"),
            AccountType.Margin,
            Currency.FromCode(GateFuturesVenue.Settle.ToUpperInvariant()),
            OmsType.Netting,
            services)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        if (_config.ProductType != product)
        {
            throw new ArgumentException(
                $"This client trades Gate's {product} market and the configuration says {_config.ProductType}.",
                nameof(config));
        }

        if (_config.Leverage is { } leverage && leverage <= 0m)
        {
            // Zero is not "no leverage" on this venue: it is the value that switches the contract to CROSS margin,
            // and cross margin wants a separate ceiling in `cross_leverage_limit` that one decimal cannot carry.
            // Accepting it would put a strategy written for a leverage nobody chose onto cross margin at whatever
            // ceiling the account was last left on, which is the exact failure a configured leverage exists to stop.
            throw new ArgumentOutOfRangeException(
                nameof(config),
                leverage,
                $"Gate reads a leverage of {GateFuturesVenue.CrossMarginLeverage} as a switch to cross margin, whose "
                + $"ceiling travels in a separate {GateFuturesVenue.CrossLeverageLimitParameter} this field cannot "
                + "carry. Configure a positive leverage for isolated margin, or leave it unset to trade at whatever "
                + "the account already holds.");
        }

        _http = new GateHttp(config, Log, requireCredentials: true);
        _instruments = product == GateProductType.Delivery
            ? new GateDeliveryInstrumentProvider(_http, config.InstrumentProvider, Log)
            : new GateFuturesInstrumentProvider(_http, config.InstrumentProvider, Log);
    }

    public InstrumentProviderBase Instruments => _instruments;

    /// <summary>Which derivative market this client trades, which decides every path it asks for.</summary>
    protected GateProductType Product => _config.ProductType;

    /// <summary>The path prefix of this client's market.</summary>
    protected string Prefix => GateFuturesVenue.Prefix(Product);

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

        await ApplyLeverageAsync(ct).ConfigureAwait(false);
        string? user = await PublishAccountStateAsync(ct).ConfigureAwait(false);

        // The private channels here want the account's own numeric user id in front of the instrument, where spot
        // takes the instrument alone. It is not in the key and cannot be configured, so it comes off the account
        // the client has just read; without it the socket is not opened rather than opened and silent.
        if (user is { Length: > 0 })
        {
            _ws = GateUserStream.Open(
                GateVenue.WsBase(_config),
                GateStream.FuturesPrefix,
                GateVenue.Credentials(_config),
                Log,
                HandleMessageAsync,
                NotifyConnected,
                NotifyDisconnected,
                _http.NowSeconds,
                [GateUserStream.Orders, GateUserStream.UserTrades, GateUserStream.FuturesBalances, GateUserStream.Positions],
                $"[{JsonSerializer.Serialize(user)},\"{GateUserStream.Everything}\"]");

            await _ws.ConnectAsync(ct).ConfigureAwait(false);
        }
        else
        {
            Log.LogWarning(
                "Gate {Product}: the account did not name a user id, so its private channels cannot be opened. Orders "
                + "and fills will be seen only by reconciliation.",
                Product);
        }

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

    /// <summary>
    /// Sets the configured leverage at the venue, per contract, before anything is traded. On this venue leverage is
    /// account state and an order carrying one is ignored, so a strategy written for 3x would otherwise be traded at
    /// whatever the account was last left on - and would backtest and paper at 3x while going live at something
    /// else, with nothing saying so.
    /// <para>
    /// One call per contract, and it covers both legs of a dual position: the leverage belongs to the contract on
    /// this venue rather than to a side.
    /// </para>
    /// <para>
    /// A refusal is logged and does not stop the node. It is usually the venue saying the account is not entitled to
    /// the figure asked for, which a node cannot fix and a person needs to read.
    /// </para>
    /// </summary>

    /// <summary>
    /// The instruments a leverage applies to: the ids the configuration named, resolved against what was loaded, or
    /// everything loaded when it named none. Naming them is what keeps this to the contracts a run will trade.
    /// </summary>
    private InstrumentClass ExpectedClass =>
        Product == GateProductType.Delivery ? InstrumentClass.Future : InstrumentClass.Swap;

    private IReadOnlyList<Instrument> Configured() =>
        _config.InstrumentProvider.LoadIds.Count > 0
            ? [.. _config.InstrumentProvider.LoadIds.Select(Find).OfType<Instrument>().DistinctBy(i => i.Id)]
            : [.. _instruments.GetAll().Concat(Services.Cache.Instruments(Venue))
                .Where(i => i.InstrumentClass == ExpectedClass).DistinctBy(i => i.Id)];

    private async Task ApplyLeverageAsync(CancellationToken ct)
    {
        lock (_gate) { _appliedLeverages.Clear(); }
        if (_config.Leverage is not { } leverage)
        {
            return;
        }

        // What this leverage is applied to, and what its ceiling is checked against: the instruments the
        // configuration NAMES, or everything loaded when it names none. This loop used to send one signed request per
        // contract in the venue's whole list - hundreds of them, past this venue's own rate budget - to set a leverage
        // on contracts the run will never touch, and the requests the venue then refused left the leverage applied to
        // some contracts and not others: a node whose positions are sized two different ways, which is worse than
        // either answer on its own.
        //
        // So a set larger than the venue's own budget for a window is refused outright rather than half-sent. The
        // bound is the venue's declared budget rather than a number chosen here, and the way out of it is to name the
        // instruments to trade - which is also the only way the ceiling check can mean anything, since the lowest
        // ceiling anywhere on a venue is not the one a run is held to.
        IReadOnlyList<Instrument> configured = Configured();
        if (configured.Count > GateVenue.RequestsPerWindow)
        {
            throw new InvalidOperationException(
                $"A leverage of {leverage.ToString(CultureInfo.InvariantCulture)} is configured and this client loaded {configured.Count} instruments, "
                + $"which is more than Gate answers in one window ({GateVenue.RequestsPerWindow}): "
                + "setting it on all of them would be refused part-way through and leave positions sized two "
                + "different ways. Name the instruments to trade under instrumentProvider.loadIds.");
        }

        // Before anything is sent. A venue asked for more leverage than it grants does not refuse - it grants
        // what it will and trades on, so the strategy would run at a size it was never tested at.
        LeverageGuard.EnsureGranted(leverage, configured, GateVenue.Venue.Value);

        string value = leverage.ToString(CultureInfo.InvariantCulture);

        foreach (Instrument instrument in configured)
        {
            try
            {
                await _http.PostSignedAsync(
                    $"{Prefix}/positions/{Uri.EscapeDataString(instrument.RawSymbol!.Value)}/leverage",
                    null,
                    new Dictionary<string, string>(StringComparer.Ordinal) { [GateFuturesVenue.LeverageParameter] = value },
                    ct).ConfigureAwait(false);
                lock (_gate) { _appliedLeverages[instrument.Id] = leverage; }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Log.LogError(
                    e,
                    "Gate refused {Leverage}x on {Instrument}; it will trade at whatever the account is set to",
                    leverage,
                    instrument.Id);
            }
        }
    }

    // ----- the private stream -----

    private Task HandleMessageAsync(string text)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            if (root.Has("error"))
            {
                JsonElement error = root.GetProperty("error");
                Log.LogWarning(
                    "Gate {Product} refused the {Channel} private subscription with {Code}: {Message}",
                    Product,
                    root.Str("channel"),
                    error.Long("code"),
                    error.Str("message"));
                return Task.CompletedTask;
            }

            if (root.Str("event") != GateStream.UpdateEvent || !root.Has("result"))
            {
                return Task.CompletedTask;
            }

            JsonElement result = root.GetProperty("result");
            switch (root.Str("channel"))
            {
                case GateStream.FuturesPrefix + GateUserStream.Orders:
                    Each(result, HandleOrderChange);
                    break;
                case GateStream.FuturesPrefix + GateUserStream.UserTrades:
                    Each(result, HandleUserTrade);
                    break;
                case GateStream.FuturesPrefix + GateUserStream.FuturesBalances:
                    Each(result, HandleBalance);
                    break;
                case GateStream.FuturesPrefix + GateUserStream.Positions:
                    Each(result, HandlePosition);
                    break;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            Log.LogWarning(e, "Gate {Product}: unreadable private stream message", Product);
        }

        return Task.CompletedTask;
    }

    private static void Each(JsonElement result, Action<JsonElement> handle)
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

    /// <summary>
    /// An order's life: the venue sends the whole order each time, with <c>status</c> <c>open</c> or
    /// <c>finished</c> and, when it is finished, a <c>finish_as</c> saying how. There is no separate accepted
    /// message, so the first <c>open</c> is the acceptance.
    /// </summary>
    private void HandleOrderChange(JsonElement o)
    {
        ClientOrderId? placed = GateVenue.FromOrderText(o.Str("text"));
        if (OrderPlacedHere(placed?.Value, o.Str("id")) is not { } order)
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
        VenueOrderId venueOrderId = new(o.Str("id"));
        if (Product == GateProductType.Delivery)
        {
            if (o.Str("contract") != Raw(marketKey) || !IsDeliveryId(venueOrderId)) { return; }
            DeliveryAcknowledgment(order).TrySetResult(o.Str("status") == "open" ? venueOrderId : null);
        }
        UnixNanos ts = OrderTime(o);

        if (o.Str("status") == "open")
        {
            if (order.Status is OrderStatus.Submitted or OrderStatus.Initialized or OrderStatus.Released)
            {
                GenerateOrderAccepted(strategyId, marketKey, clientOrderId, venueOrderId, ts);
            }
            else if (!order.IsClosed && o.Dec("size") != 0m)
            {
                Quantity quantity = GateFuturesVenue.MarketQuantity(instrument, Math.Abs(o.Dec("size")));
                Price? price = o.Dec("price") > 0m ? instrument.MakePrice(o.Dec("price")) : order.Price;
                if (order.Status == OrderStatus.PendingUpdate || order.Quantity != quantity || order.Price != price)
                {
                    GenerateOrderUpdated(strategyId, marketKey, clientOrderId, venueOrderId, quantity, price, null, ts);
                }
            }

            return;
        }

        if (order.IsClosed) { return; }
        switch (o.Str("finish_as"))
        {
            case "filled":
                // The fills arrive on the user-trades channel with the venue's own trade ids.
                break;
            case "stp":
                Log.LogWarning("Gate {Product} canceled order {OrderId} through self-trade prevention (stp)", Product, venueOrderId);
                GenerateOrderCanceled(strategyId, marketKey, clientOrderId, venueOrderId, ts);
                break;
            case "cancelled":
            case "ioc":
            case "auto_deleveraged":
            case "reduce_only":
            case "position_closed":
                GenerateOrderCanceled(strategyId, marketKey, clientOrderId, venueOrderId, ts);
                break;
            case "liquidated":
            case "reduce_out":
                GenerateOrderCanceled(strategyId, marketKey, clientOrderId, venueOrderId, ts);
                break;
            default:
                GenerateOrderExpired(strategyId, marketKey, clientOrderId, venueOrderId, ts);
                break;
        }
    }

    private void HandleUserTrade(JsonElement t)
    {
        ClientOrderId? placed = GateVenue.FromOrderText(t.Str("text"));
        if (OrderPlacedHere(placed?.Value, t.Str("order_id")) is not { } order)
        {
            return;
        }

        ClientOrderId clientOrderId = order.ClientOrderId;
        MarketKey marketKey = order.MarketKey;
        if (Find(marketKey) is not { } instrument)
        {
            return;
        }

        if (t.Dec("price") <= 0m || t.Dec("size") == 0m) { return; }
        // Signed contracts, as on every size this market reports: the sign is the side.
        decimal contracts = t.Dec("size");
        Quantity filled = GateFuturesVenue.MarketQuantity(instrument, Math.Abs(contracts));
        Price price = instrument.MakePrice(t.Dec("price"));
        if (filled.Value <= 0m || price.Value <= 0m) { return; }
        string tradeId = t.Str("id");
        lock (_gate)
        {
            if (tradeId.Length > 0 && !_seenTrades.Add((marketKey, t.Str("order_id"), tradeId)))
            {
                return;
            }
        }

        LiquiditySide liquidity = t.Str("role") == "maker" ? LiquiditySide.Maker : LiquiditySide.Taker;

        GenerateOrderFilled(
            order.StrategyId,
            marketKey,
            clientOrderId,
            new VenueOrderId(t.Str("order_id")),
            null,
            new TradeId(tradeId.Length > 0 ? tradeId : Guid.NewGuid().ToString("N")),
            contracts >= 0m ? OrderSide.Buy : OrderSide.Sell,
            order.Type,
            filled,
            price,
            instrument.SettlementCurrency,

            t.Str("fee").Length != 0 ? new Money(t.Dec("fee"), instrument.SettlementCurrency)
                : instrument.CalculateCommission(filled, price, liquidity),
            liquidity,
            t.Has("create_time_ms") ? t.FractionalMilliseconds("create_time_ms") : t.FractionalSeconds("create_time"));
    }

    private void HandleBalance(JsonElement b)
    {
        if (!b.Has("balance"))
        {
            return;
        }

        Currency currency = Currency.FromCode(GateFuturesVenue.Settle.ToUpperInvariant());
        decimal total = b.Dec("balance");
        List<AccountBalance> all;
        lock (_gate)
        {
            // A balance-only update carries no new information about margin in use.
            decimal reserved = b.Has("available") ? total - b.Dec("available")
                : _balances.TryGetValue(currency, out var previous) ? previous.Locked.Amount : 0m;
            _balances[currency] = AccountBalance.Of(new Money(total, currency),
                new Money(Math.Clamp(reserved, 0m, Math.Max(total, 0m)), currency));
            all = _balances.Values.ToList();
        }

        GenerateAccountState(all, [], reported: true, b.Has("time_ms") ? b.Ms("time_ms") : Clock.Timestamp, leverages: AppliedLeverages());
    }

    private void HandlePosition(JsonElement p)
    {
        if (Find(GateFuturesVenue.ToMarketKey(p.Str("contract"))) is not { } instrument)
        {
            return;
        }

        Log.LogDebug(
            "Gate {Product} position {Instrument}: {Quantity}",
            Product,
            instrument.Id,
            GateFuturesVenue.MarketQuantity(instrument, Math.Abs(p.Dec("size"))));
    }

    /// <summary>
    /// Reads the settlement account and publishes it, answering with the account's numeric user id - which the
    /// private channels need and nothing else supplies.
    /// </summary>
    private async Task<string?> PublishAccountStateAsync(CancellationToken ct)
    {
        try
        {
            JsonElement data = await _http.GetSignedAsync(Prefix + "/accounts", null, ct).ConfigureAwait(false);
            if (data.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            Currency currency = Currency.FromCode(data.Str("currency") is { Length: > 0 } code ? code : GateFuturesVenue.Settle.ToUpperInvariant());
            decimal total = data.Dec("total");
            decimal available = data.Dec("available");
            List<AccountBalance> all;
            lock (_gate)
            {
                _balances[currency] = AccountBalance.Of(
                    new Money(total, currency),
                    new Money(Math.Max(0m, total - available), currency));
                all = _balances.Values.ToList();
            }

            GenerateAccountState(all, [], reported: true, Clock.Timestamp, leverages: AppliedLeverages());
            return data.Str("user");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.LogError(e, "Failed to load Gate {Product} account state", Product);
            return null;
        }
    }

    // ----- commands -----

    public override async Task SubmitOrderAsync(SubmitOrder command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        Order order = command.Order;
        if (Find(order.MarketKey) is not { } instrument)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, $"instrument {order.MarketKey} unknown to the Gate {Product} client", Clock.Timestamp);
            return;
        }

        if (order.DisplayQuantity is not null)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "The Gate derivatives order cannot represent a display quantity.", Clock.Timestamp);
            return;
        }

        if (order.IsPostOnly && order.TimeInForce is (TimeInForce.Ioc or TimeInForce.Fok))
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "A post-only Gate order cannot use an immediate lifetime.", Clock.Timestamp);
            return;
        }

        if (order.TimeInForce is not (TimeInForce.Gtc or TimeInForce.Ioc or TimeInForce.Fok))
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "Gate cannot represent this order lifetime.", Clock.Timestamp);
            return;
        }

        if (GateVenue.ToOrderText(order.ClientOrderId) is not { } text)
        {
            GenerateOrderRejected(
                order.StrategyId,
                order.MarketKey,
                order.ClientOrderId,
                $"Gate carries a client order id in the order's text field and accepts at most {GateVenue.MaxClientOrderIdLength} "
                + $"characters of letters, digits and \"{GateVenue.ClientOrderIdExtraCharacters}\" there",
                Clock.Timestamp);
            return;
        }

        if (order.Type is not (OrderType.Market or OrderType.Limit))
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, $"order type {order.Type} is not supported by the Gate {Product} client", Clock.Timestamp);
            return;
        }

        if (order.IsQuoteQuantity)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, $"Gate {Product} sizes an order in contracts, so a quote quantity cannot be sent", Clock.Timestamp);
            return;
        }

        long contracts;
        try
        {
            contracts = GateFuturesVenue.ToContracts(instrument, order.Quantity);
        }
        catch (ArgumentException e)
        {
            // A quantity that is not a whole number of contracts, which the engine should have rounded already.
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, e.Message, Clock.Timestamp);
            return;
        }

        Dictionary<string, object> body = new(StringComparer.Ordinal)
        {
            ["text"] = text,
            ["contract"] = instrument.RawSymbol!.Value,

            // The sign IS the side on this market: there is no side field on the order at all.
            ["size"] = order.IsBuy ? contracts : -contracts,
        };

        if (order.IsReduceOnly)
        {
            body["reduce_only"] = true;
        }

        if (order.Type == OrderType.Limit)
        {
            body["price"] = Json.Fmt(order.Price!.Value.Value);
            body["tif"] = order.IsPostOnly && order.TimeInForce is not TimeInForce.Ioc
                ? "poc"
                : order.TimeInForce switch
                {
                    TimeInForce.Ioc => "ioc",
                    TimeInForce.Fok => "fok",
                    _ => "gtc",
                };
        }
        else
        {
            // The venue has no market order type. A price of zero with immediate-or-cancel is one: it crosses what
            // it can and leaves nothing resting, which is what a market order means.
            body["price"] = MarketPrice;
            body["tif"] = "ioc";
        }

        GenerateOrderSubmitted(order.StrategyId, order.MarketKey, order.ClientOrderId, Clock.Timestamp);
        try
        {
            JsonElement reply = await _http.PostSignedAsync(Prefix + "/orders", body, null, ct).ConfigureAwait(false);
            if (Product == GateProductType.Delivery && reply.ValueKind == JsonValueKind.Object
                && reply.Str("contract") == Raw(order.MarketKey) && reply.Str("text") == text
                && reply.Str("id") is { Length: > 0 } number && IsDeliveryId(new VenueOrderId(number)))
            {
                DeliveryAcknowledgment(order).TrySetResult(reply.Str("status") == "finished" ? null : new VenueOrderId(number));
            }
        }
        catch (GateApiException e)
        {
            if (Product == GateProductType.Delivery) { DeliveryAcknowledgment(order).TrySetResult(null); }
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, e.Msg.Length > 0 ? e.Msg : e.Message, Clock.Timestamp);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, e.Message, Clock.Timestamp);
        }
    }

    /// <summary>
    /// The price that makes an order a market order on this venue. Zero, with immediate-or-cancel; it is a named
    /// constant because a literal zero in an order body reads like a bug rather than like the venue's own rule.
    /// </summary>
    private const string MarketPrice = "0";

    /// <summary>
    /// Amends a resting order. The venue takes a new size, a new price, or both, and its own rules are worth
    /// knowing: the side cannot change, a size at or below what has already filled cancels the order instead, and
    /// growing a reduce-only order may cancel other reduce-only orders on the same position.
    /// </summary>
    public override async Task ModifyOrderAsync(ModifyOrder command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command.TriggerPrice is not null)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, $"the Gate {Product} client places no triggered orders, so there is no trigger price to change", Clock.Timestamp);
            return;
        }

        if (command.Price is null && command.Quantity is null)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, "Gate needs a price or a size to amend an order to", Clock.Timestamp);
            return;
        }

        Dictionary<string, object> body = new(StringComparer.Ordinal);
        if (command.Price is { } price)
        {
            body["price"] = Json.Fmt(price.Value);
        }

        if (command.Quantity is { } quantity)
        {
            if (Find(command.MarketKey) is not { } instrument)
            {
                GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, $"instrument {command.MarketKey} unknown to the Gate {Product} client", Clock.Timestamp);
                return;
            }

            // The sign of a Gate contract size selects its side. A missing or conflicting identity cannot supply it.
            Order? byVenue = command.VenueOrderId is { } id ? Services.Cache.OrderForVenueId(id) : null;
            Order? order = Services.Cache.Order(command.ClientOrderId) ?? byVenue;
            if (order is null || (byVenue is not null && byVenue != order)
                || order.MarketKey != command.MarketKey || order.StrategyId != command.StrategyId
                || (order.VenueOrderId is { } known && command.VenueOrderId is { } given && known != given)
                || (order.AccountId is { } account && account != AccountId))
            {
                GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                    $"Cannot determine the side of this Gate {Product} order", Clock.Timestamp);
                return;
            }

            long contracts;
            try
            {
                contracts = GateFuturesVenue.ToContracts(instrument, quantity);
            }
            catch (ArgumentException e)
            {
                GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, e.Message, Clock.Timestamp);
                return;
            }

            body["size"] = order.IsBuy ? contracts : -contracts;
        }

        GenerateOrderPendingUpdate(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, Clock.Timestamp);
        try
        {
            await _http
                .PutSignedAsync($"{Prefix}/orders/{Uri.EscapeDataString(OrderPath(command.ClientOrderId, command.VenueOrderId))}", body, null, ct)
                .ConfigureAwait(false);
        }
        catch (GateApiException e)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, e.Msg.Length > 0 ? e.Msg : e.Message, Clock.Timestamp);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, e.Message, Clock.Timestamp);
        }
    }

    public override Task CancelAllOrdersAsync(CancelAllOrders command, CancellationToken ct)
        => base.CancelAllOrdersAsync(command, ct);

    public override async Task CancelOrderAsync(CancelOrder command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        ct.ThrowIfCancellationRequested();
        var id = command.VenueOrderId;
        GenerateOrderPendingCancel(command.StrategyId, command.MarketKey, command.ClientOrderId, id, Clock.Timestamp);
        try
        {
            if (Product == GateProductType.Delivery)
            {
                var order = Services.Cache.Order(command.ClientOrderId);
                if (order is not null && (order.MarketKey != command.MarketKey || order.IsClosed
                    || order.AccountId is { } account && account != AccountId
                    || order.VenueOrderId is { } cached && id.HasValue && id != cached))
                {
                    throw new InvalidOperationException("The delivery cancellation does not match an active order.");
                }
                id ??= order?.VenueOrderId;
                if (!id.HasValue && order is not null)
                {
                    // A client text value is not a delivery cancellation ID. Both
                    // the POST response and the user stream can supply the ID.
                    id = await DeliveryAcknowledgment(order).Task.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                }
                if (!IsDeliveryId(id) || order?.IsClosed == true)
                {
                    throw new InvalidOperationException("No confirmed active Gate delivery order ID is available.");
                }
            }
            await _http
                .DeleteSignedAsync($"{Prefix}/orders/{Uri.EscapeDataString(OrderPath(command.ClientOrderId, id))}", null, ct)
                .ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            string reason = e is GateApiException { Msg.Length: > 0 } venue ? venue.Msg : e.Message;
            GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, id, reason, Clock.Timestamp);
        }
    }

    // ----- reports -----

    public override async Task<ExecutionMassStatus?> GenerateMassStatusAsync(UnixNanos? since, CancellationToken ct)
    {
        IReadOnlyList<OrderStatusReport> orders = await GenerateOrderStatusReportsAsync(null, since, null, openOnly: true, ct).ConfigureAwait(false);
        IReadOnlyList<FillReport> fills = await GenerateFillReportsAsync(null, null, since, null, ct).ConfigureAwait(false);
        IReadOnlyList<PositionStatusReport> positions = await GeneratePositionStatusReportsAsync(null, null, null, ct).ConfigureAwait(false);
        return new ExecutionMassStatus(ClientId, AccountId, Venue, orders, fills, positions, Clock.Timestamp, Guid.NewGuid());
    }

    public override async Task<OrderStatusReport?> GenerateOrderStatusReportAsync(MarketKey marketKey, ClientOrderId? clientOrderId, VenueOrderId? venueOrderId, CancellationToken ct)
    {
        if (Product == GateProductType.Delivery)
        {
            if (venueOrderId is null && clientOrderId is { } client && Services.Cache.Order(client) is { } order
                && order.MarketKey == marketKey && (order.AccountId is null || order.AccountId == AccountId))
            {
                venueOrderId = order.VenueOrderId;
                if (venueOrderId is null && _deliveryIds.TryGetValue(order, out var ack) && ack.Task.IsCompletedSuccessfully)
                {
                    venueOrderId = await ack.Task.ConfigureAwait(false);
                }
            }
            if (!IsDeliveryId(venueOrderId)) { return null; }
        }
        try
        {
            JsonElement o = await _http
                .GetSignedAsync($"{Prefix}/orders/{Uri.EscapeDataString(OrderPath(clientOrderId, venueOrderId))}", null, ct)
                .ConfigureAwait(false);

            return o.ValueKind == JsonValueKind.Object ? ParseOrder(o) : null;
        }
        catch (GateApiException)
        {
            return null;
        }
    }

    public override async Task<IReadOnlyList<OrderStatusReport>> GenerateOrderStatusReportsAsync(MarketKey? marketKey, UnixNanos? start, UnixNanos? end, bool openOnly, CancellationToken ct)
    {
        Dictionary<string, string> query = new(StringComparer.Ordinal);
        if (marketKey is { } id) { query["contract"] = Raw(id); }

        Dictionary<(MarketKey, VenueOrderId), OrderStatusReport> reports = [];
        foreach (string status in openOnly ? new[] { "open" } : new[] { "open", "finished" })
        {
            query["status"] = status;
            await foreach (JsonElement row in _http.PagesAsync(Prefix + "/orders", query, ct).ConfigureAwait(false))
            {
                if (ParseOrder(row) is { } report && (marketKey is null || marketKey == report.MarketKey)
                    && (openOnly ? report.IsOpen : ((start is null || report.TsLast >= start) && (end is null || report.TsLast <= end))))
                {
                    reports[(report.MarketKey, report.VenueOrderId)] = report;
                }
            }
        }

        return [.. reports.Values];
    }

    public override async Task<IReadOnlyList<FillReport>> GenerateFillReportsAsync(MarketKey? marketKey, VenueOrderId? venueOrderId, UnixNanos? start, UnixNanos? end, CancellationToken ct)
    {
        Dictionary<string, string> query = new(StringComparer.Ordinal);
        if (marketKey is { } id)
        {
            query["contract"] = Raw(id);
        }

        if (venueOrderId is { } v)
        {
            query["order"] = v.Value;
        }

        List<FillReport> fills = new();
        bool timed = Product == GateProductType.Futures && (start.HasValue || end.HasValue);
        if (timed)
        {
            query["from"] = ((start?.Value ?? 0L) / UnixNanos.NanosPerSecond).ToString(CultureInfo.InvariantCulture);
            query["to"] = ((end ?? Clock.Timestamp).Value / UnixNanos.NanosPerSecond).ToString(CultureInfo.InvariantCulture);
            // The time-range endpoint does not accept a per-order filter.
            query.Remove("order");
        }

        string path = Prefix + (timed ? "/my_trades_timerange" : "/my_trades");
        await foreach (JsonElement t in _http.PagesAsync(path, query, ct).ConfigureAwait(false))
        {
            if (Find(GateFuturesVenue.ToMarketKey(t.Str("contract"))) is not { } instrument
                || (marketKey is { } requested && requested != instrument.Id)
                || (venueOrderId is { } order && order.Value != t.Str("order_id")))
            {
                continue;
            }

            UnixNanos at = t.FractionalSeconds("create_time");
            if ((start is { } from && at < from) || (end is { } to && at > to))
            {
                continue;
            }

            decimal contracts = t.Dec("size");
            fills.Add(new FillReport(
                AccountId,
                instrument.Id,
                new VenueOrderId(t.Str("order_id")),
                new TradeId(t.Has("trade_id") ? t.Str("trade_id") : t.Str("id")),
                contracts >= 0m ? OrderSide.Buy : OrderSide.Sell,
                GateFuturesVenue.MarketQuantity(instrument, Math.Abs(contracts)),
                instrument.MakePrice(t.Dec("price")),
                new Money(t.Dec("fee"), instrument.SettlementCurrency),
                t.Str("role") == "maker" ? LiquiditySide.Maker : LiquiditySide.Taker,
                at,
                Clock.Timestamp,
                Guid.NewGuid(),
                GateVenue.FromOrderText(t.Str("text"))));
        }

        return fills;
    }

    /// <summary>
    /// What the account holds, which a spot account never has. The venue counts a position in contracts and SIGNS
    /// it - negative is short - so the size becomes base currency here and the sign becomes the side.
    /// </summary>
    public override async Task<IReadOnlyList<PositionStatusReport>> GeneratePositionStatusReportsAsync(MarketKey? marketKey, UnixNanos? start, UnixNanos? end, CancellationToken ct)
    {
        List<PositionStatusReport> reports = new();
        JsonElement data = await _http.GetSignedAsync(Prefix + "/positions", null, ct).ConfigureAwait(false);
        if (data.ValueKind != JsonValueKind.Array)
        {
            return reports;
        }

        foreach (JsonElement p in data.EnumerateArray())
        {
            if (Find(GateFuturesVenue.ToMarketKey(p.Str("contract"))) is not { } instrument
                || (marketKey is { } wanted && instrument.Id != wanted))
            {
                continue;
            }

            decimal contracts = p.Dec("size");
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
                GateFuturesVenue.MarketQuantity(instrument, Math.Abs(contracts)),
                Clock.Timestamp,
                Clock.Timestamp,
                Guid.NewGuid(),
                null,
                p.Dec("entry_price") > 0m ? p.Dec("entry_price") : null));
        }

        return reports;
    }

    // ----- helpers -----

    private static string Raw(MarketKey id) => GateFuturesVenue.ToRawSymbol(id);

    private Instrument? Find(MarketKey id) =>
        _instruments.Find(id) ?? (Services.Cache.Instrument(id) is { } cached && cached.InstrumentClass == ExpectedClass ? cached : null);

    private TaskCompletionSource<VenueOrderId?> DeliveryAcknowledgment(Order order) =>
        _deliveryIds.GetValue(order, static _ => new(TaskCreationOptions.RunContinuationsAsynchronously));

    private static bool IsDeliveryId(VenueOrderId? id) =>
        id.HasValue && long.TryParse(id.Value.Value, NumberStyles.None, CultureInfo.InvariantCulture, out long number) && number > 0;

    /// <summary>
    /// Delivery requires the venue ID. Perpetuals take either that or the user's <c>text</c> id, and the
    /// text id works only while the order is resting and for a minute after it closes - so the venue id is preferred
    /// wherever one is known.
    /// </summary>
    private static string OrderPath(ClientOrderId? clientOrderId, VenueOrderId? venueOrderId) =>
        venueOrderId is { } v ? v.Value
        : clientOrderId is { } c && GateVenue.ToOrderText(c) is { } text ? text
        : throw new ArgumentException("Gate needs an order id or a client order id to act on an order.", nameof(venueOrderId));

    private static UnixNanos OrderTime(JsonElement row) =>
        row.Dec("finish_time") > 0m ? row.FractionalSeconds("finish_time")
        : row.Dec("update_time") > 0m ? row.FractionalSeconds("update_time") : row.FractionalSeconds("create_time");

    private OrderStatusReport? ParseOrder(JsonElement o)
    {
        if (Find(GateFuturesVenue.ToMarketKey(o.Str("contract"))) is not { } instrument)
        {
            return null;
        }

        decimal contracts = o.Dec("size");
        if (contracts == 0m) { return null; }
        decimal left = o.Dec("left");
        Quantity size = GateFuturesVenue.MarketQuantity(instrument, Math.Abs(contracts));
        Quantity filled = GateFuturesVenue.MarketQuantity(instrument, Math.Max(0m, Math.Abs(contracts) - Math.Abs(left)));
        decimal price = o.Dec("price");
        decimal fillPrice = o.Dec("fill_price");

        // A price of zero is the market order this client sent as one, not a limit at nothing.
        bool limit = price > 0m;
        OrderStatus status = o.Str("status") == "open"
            ? filled.Value > 0m ? OrderStatus.PartiallyFilled : OrderStatus.Accepted
            : o.Str("finish_as") switch
            {
                "filled" => OrderStatus.Filled,
                "stp" or "cancelled" or "ioc" or "reduce_only" or "position_closed" or "liquidated" or "auto_deleveraged" or "reduce_out" => OrderStatus.Canceled,
                _ => OrderStatus.Expired,
            };

        return new OrderStatusReport(
            AccountId,
            instrument.Id,
            GateVenue.FromOrderText(o.Str("text")),
            new VenueOrderId(o.Str("id")),
            contracts >= 0m ? OrderSide.Buy : OrderSide.Sell,
            limit ? OrderType.Limit : OrderType.Market,
            o.Str("tif") switch
            {
                "ioc" => TimeInForce.Ioc,
                "fok" => TimeInForce.Fok,
                _ => TimeInForce.Gtc,
            },
            status,
            size,
            filled,
            o.FractionalSeconds("create_time"),
            OrderTime(o),
            Clock.Timestamp,
            Guid.NewGuid(),
            limit ? instrument.MakePrice(price) : null,
            null,
            TriggerType.Default,
            null,
            TrailingOffsetType.Price,
            null,
            filled.Value > 0m && fillPrice > 0m ? fillPrice : null,
            o.Str("tif") == "poc",
            o.Bool("is_reduce_only"),
            null,
            null,
            ContingencyType.None,
            o.Str("finish_as") == "stp" ? "stp" : null);
    }
}
