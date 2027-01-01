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

namespace Bytex.Adapters.Kraken;

/// <summary>
/// The spot platform's private endpoints and the words it uses for an order.
/// </summary>
internal static class KrakenSpot
{
    public const string AddOrderPath = KrakenVenue.RestVersion + "/private/AddOrder";
    public const string AmendOrderPath = KrakenVenue.RestVersion + "/private/AmendOrder";
    public const string CancelOrderPath = KrakenVenue.RestVersion + "/private/CancelOrder";
    public const string CancelAllPath = KrakenVenue.RestVersion + "/private/CancelAll";
    public const string BalancePath = KrakenVenue.RestVersion + "/private/BalanceEx";
    public const string OpenOrdersPath = KrakenVenue.RestVersion + "/private/OpenOrders";
    public const string ClosedOrdersPath = KrakenVenue.RestVersion + "/private/ClosedOrders";
    public const string QueryOrdersPath = KrakenVenue.RestVersion + "/private/QueryOrders";
    public const string TradesHistoryPath = KrakenVenue.RestVersion + "/private/TradesHistory";

    /// <summary>
    /// Where the socket token comes from. The private socket is authenticated with a short-lived token fetched over
    /// REST rather than by signing the connection, so the socket cannot be opened without a working key even to
    /// listen.
    /// </summary>
    public const string WebSocketsTokenPath = KrakenVenue.RestVersion + "/private/GetWebSocketsToken";

    /// <summary>The private channels a trading node needs: what happens to its orders, and what its balances do.</summary>
    public const string ExecutionsChannel = "executions";

    /// <inheritdoc cref="ExecutionsChannel"/>
    public const string BalancesChannel = "balances";

    /// <summary>
    /// The flag that makes a limit order maker-only. The venue takes its order flags as one comma-separated field,
    /// so a client adding a second flag has to append rather than replace.
    /// </summary>
    public const string PostOnlyFlag = "post";

    /// <summary>
    /// The field a broker id travels in, on the order itself. Kraken runs a broker programme - it calls it the API
    /// Partner Program - and publishes the mechanism: <c>AddOrder</c> and <c>AddOrderBatch</c> take a
    /// <c>broker</c> parameter carrying the partner's own Kraken IIBAN.
    /// </summary>
    public const string BrokerField = "broker";

    /// <summary>The order types this adapter sends, in the venue's spelling.</summary>
    public static string OrderType(Core.Model.OrderType type, bool buy) => type switch
    {
        Core.Model.OrderType.Market => "market",
        Core.Model.OrderType.Limit => "limit",

        // The venue names a trigger order by which way it is protecting rather than by which way it points, so the
        // side decides the name: a stop below the market is a stop-loss and one above it is a take-profit, and the
        // same two words cover a buy pointing the other way.
        Core.Model.OrderType.StopMarket => buy ? "stop-loss" : "stop-loss",
        Core.Model.OrderType.StopLimit => "stop-loss-limit",
        Core.Model.OrderType.MarketIfTouched => "take-profit",
        Core.Model.OrderType.LimitIfTouched => "take-profit-limit",
        _ => throw new NotSupportedException($"Kraken spot does not take a {type} order."),
    };

    /// <summary>What the venue calls the life a time-in-force gives an order.</summary>
    public static string TimeInForce(Core.Model.TimeInForce tif) => tif switch
    {
        Core.Model.TimeInForce.Ioc => "IOC",
        Core.Model.TimeInForce.Fok => "FOK",
        Core.Model.TimeInForce.Gtd => "GTD",
        _ => "GTC",
    };

    /// <summary>
    /// The engine's order status for one of the venue's. <c>pending_new</c> is an order the venue has taken and not
    /// yet worked, which is submitted rather than accepted - reading it as accepted would report a resting order
    /// that is not resting yet.
    /// </summary>
    public static OrderStatus Status(string status) => status switch
    {
        "pending" or "pending_new" => OrderStatus.Submitted,
        "new" or "open" => OrderStatus.Accepted,
        "partially_filled" => OrderStatus.PartiallyFilled,
        "filled" or "closed" => OrderStatus.Filled,
        "canceled" => OrderStatus.Canceled,
        "expired" => OrderStatus.Expired,
        "triggered" => OrderStatus.Triggered,
        _ => OrderStatus.Accepted,
    };
}

/// <summary>
/// Order routing and execution reporting for Kraken spot.
/// <para>
/// One fact about this platform shapes the whole client: the venue serves public market data and private data on two
/// different hosts and refuses each on the other's. So this client opens <c>ws-auth.kraken.com</c> and nothing else,
/// and the address is derived from the configured public base rather than written out separately - a host pointing
/// the adapter at a recording moves both halves at once.
/// </para>
/// <para>
/// The socket is not signed. It is opened with a short-lived token fetched from a signed REST call, so a key that
/// cannot sign cannot even listen, and the token is asked for again before every connection attempt.
/// </para>
/// <para>
/// NOTHING BELOW THE PUBLIC ENDPOINTS HAS BEEN EXERCISED AGAINST THE LIVE VENUE. Every measurable fact in this
/// adapter was measured, and the private half is not measurable without a key: the platform answers an unsigned
/// request with "EAPI:Invalid key" before it validates anything else, and its socket answers an untokened
/// subscription with "ESession:Invalid session" before it looks at the rest of the message. Four different
/// <c>cl_ord_id</c> shapes - absent, the engine's own, a UUID and a two-character string - all produced the same
/// session error, so even the shape of a client order id this venue accepts is unverified. What is here follows the
/// venue's published contract.
/// </para>
/// </summary>
public sealed class KrakenExecutionClient : ExecutionClientBase
{
    // Spot allows fifteen requests in fifteen seconds, and orders need most of them.
    private static readonly TimeSpan _heldReadSpacing = TimeSpan.FromSeconds(5);

    private readonly KrakenExecutionClientConfig _config;
    private readonly KrakenHttp _http;
    private readonly KrakenInstrumentProvider _instruments;
    private readonly Dictionary<Currency, AccountBalance> _balances = new();
    private readonly HashSet<string> _seenTrades = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Order, object> _accepted = new();
    private IReadOnlyDictionary<string, string> _assetCodes = new Dictionary<string, string>(StringComparer.Ordinal);
    private WebSocketClient? _ws;
    private string? _token;
    private CancellationTokenSource _session = new();
    private bool _heldStale;
    private bool _readingHeld;

    // Longer than the spacing, so a read that keeps failing does not spend the budget on trying.
    internal TimeSpan HeldReadRetry { get; set; } = TimeSpan.FromSeconds(15);

    public KrakenExecutionClient(ClientId clientId, KrakenExecutionClientConfig config, TradingRuntimeServices services)
        : base(
            clientId,
            KrakenVenue.Venue,
            new AccountId($"{KrakenVenue.Venue}-SPOT"),
            AccountType.Cash,
            null,
            OmsType.Netting,
            services)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        if (_config.ProductType != KrakenProductType.Spot)
        {
            throw new ArgumentException(
                $"This client trades Kraken's spot platform and the configuration says {_config.ProductType}. "
                + "The futures platform is KrakenFuturesExecutionClient.",
                nameof(config));
        }

        _http = new KrakenHttp(config, Log, requireCredentials: true);
        _instruments = new KrakenInstrumentProvider(_http, config.InstrumentProvider, Log);
    }

    public KrakenInstrumentProvider Instruments => _instruments;

    // ----- connection -----

    public override async Task ConnectAsync(CancellationToken ct)
    {
        await _instruments.InitializeAsync(ct).ConfigureAwait(false);
        foreach (Instrument instrument in _instruments.GetAll())
        {
            if (Services.Cache.Instrument(instrument.Id) is null)
            {
                (Services.Cache as Core.Caching.Cache)?.AddInstrument(instrument);
            }
        }

        // A configured leverage is a no-op here and says so rather than being applied to something. Kraken spot
        // offers margin trading and this client trades the cash account, so there is no per-symbol leverage to set
        // and an order that carried one would be refused.
        if (_config.Leverage is { } leverage)
        {
            Log.LogInformation(
                "Kraken spot trades a cash account, so the configured leverage of {Leverage} is not applied. Its "
                + "futures platform is the family that takes one.",
                leverage);
        }

        // The venue keys a private balance by ASSET ID - ZUSD, XXBT - and not by the code its pairs are
        // denominated in, so the two have to be mapped before a balance means anything. Read from the venue's own
        // public asset list rather than written down here: 849 assets, eleven of them with a legacy id.
        _assetCodes = await KrakenVenue.AssetCodesAsync(_http, ct).ConfigureAwait(false);

        await PublishAccountStateAsync(ct).ConfigureAwait(false);
        await OpenPrivateSocketAsync(ct).ConfigureAwait(false);
        NotifyConnected();
    }

    private async Task OpenPrivateSocketAsync(CancellationToken ct)
    {
        _token = await TokenAsync(ct).ConfigureAwait(false);
        lock (_gate)
        {
            if (_session.IsCancellationRequested)
            {
                _session = new CancellationTokenSource();
            }
        }

        _ws = new WebSocketClient(new WebSocketClientConfig
        {
            Url = KrakenVenue.PrivateWsAddress(_config),
            PingMessage = KrakenStream.PingMessage,
        }, Log)
        {
            OnText = HandleMessageAsync,
            OnConnected = async isReconnect =>
            {
                if (isReconnect)
                {
                    // A token is good for one connection and expires; a reconnection that reused the old one would
                    // open a socket and be refused by every subscription on it.
                    _token = await TokenAsync(CancellationToken.None).ConfigureAwait(false);
                }

                Subscribe();
                if (isReconnect)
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

        // No Subscribe() here: OnConnected fires on the first connection as well as on a reconnection, so a call
        // beside it would subscribe every private channel twice and the venue would send every execution twice.
        await _ws.ConnectAsync(ct).ConfigureAwait(false);
    }

    private void Subscribe()
    {
        if (_token is not { Length: > 0 } token)
        {
            return;
        }

        _ws?.SendText(KrakenStream.Subscribe(new { channel = KrakenSpot.ExecutionsChannel, token, snap_orders = true }));
        _ws?.SendText(KrakenStream.Subscribe(new { channel = KrakenSpot.BalancesChannel, token }));
    }

    private async Task<string?> TokenAsync(CancellationToken ct)
    {
        try
        {
            JsonElement data = await _http.PostSignedAsync(KrakenSpot.WebSocketsTokenPath, null, ct).ConfigureAwait(false);
            return data.Str("token");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.LogError(e, "Kraken spot would not issue a socket token, so no order events will arrive");
            return null;
        }
    }

    public override async Task DisconnectAsync(CancellationToken ct)
    {
        await _session.CancelAsync().ConfigureAwait(false);
        if (_ws is not null)
        {
            await _ws.DisposeAsync().ConfigureAwait(false);
            _ws = null;
        }

        NotifyDisconnected("disconnect requested");
    }

    protected override void OnDispose()
    {
        _session.Cancel();
        _ws?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _http.Dispose();
    }

    // ----- helpers -----

    private static string Raw(MarketKey id) => KrakenVenue.ToRawSymbol(id);

    private Instrument? Find(MarketKey id) => _instruments.Find(id) ?? Services.Cache.Instrument(id);

    private Instrument? FindByRaw(string rawSymbol) =>
        _instruments.FindRestPair(rawSymbol) ?? Find(KrakenVenue.ToMarketKey(KrakenVenue.ToWireSymbol(rawSymbol.ToUpperInvariant())));

    // ----- the private stream -----

    private Task HandleMessageAsync(string text)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            if (root.Has("method"))
            {
                if (root.TryGetProperty("success", out JsonElement success) && success.ValueKind == JsonValueKind.False)
                {
                    Log.LogWarning("Kraken spot refused a private stream request: {Error}", root.Str("error"));
                }

                return Task.CompletedTask;
            }

            if (!root.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
            {
                return Task.CompletedTask;
            }

            switch (root.Str("channel"))
            {
                case KrakenSpot.ExecutionsChannel:
                    foreach (JsonElement row in data.EnumerateArray())
                    {
                        HandleExecution(row);
                    }

                    ReadHeldAmountsAgain();
                    break;

                case KrakenSpot.BalancesChannel:
                    lock (_gate)
                    {
                        var omitted = root.Str("type") == "snapshot" ? _balances.Keys.ToHashSet() : null;
                        foreach (JsonElement row in data.EnumerateArray())
                        {
                            HandleBalance(row);
                            if (row.Str("asset") is { Length: > 0 } asset && row.Str("wallet_type") is ("" or "spot"))
                            {
                                omitted?.Remove(Currency.FromCode(CodeFor(asset)));
                            }
                        }
                        if (omitted is not null) { foreach (Currency code in omitted) { _balances.Remove(code); } }
                    }

                    GenerateAccountState(Snapshot(), [], reported: true, Clock.Timestamp);
                    break;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            Log.LogWarning(e, "Kraken spot: unreadable private stream message");
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// One thing that happened to an order. The venue puts the kind of event in <c>exec_type</c> and the order's
    /// resulting state in <c>order_status</c>, and a fill carries both - so the event decides what is reported and
    /// the status is only used where there is no event to read.
    /// </summary>
    private void HandleExecution(JsonElement e)
    {
        // An order this node placed, or nothing. Both halves are the same case - a message with no client order id
        // and a message carrying somebody else's - and this used to keep the second, reporting it under a made-up
        // "EXTERNAL" strategy that the engine then dropped with a warning. Both ids are tried, because a venue may
        // echo an id it was not sent and the engine keeps an index by venue order id for exactly that.
        if (OrderPlacedHere(e.Str("cl_ord_id"), e.Str("order_id")) is not { } order)
        {
            return;
        }

        ClientOrderId known = order.ClientOrderId;
        MarketKey marketKey = order.MarketKey;
        if (Find(marketKey) is not { } instrument)
        {
            return;
        }

        StrategyId strategyId = order.StrategyId;
        VenueOrderId venueOrderId = new(e.Str("order_id"));
        UnixNanos ts = e.Iso("timestamp") is var stamped && stamped != default ? stamped : Clock.Timestamp;

        if (order.IsClosed && e.Str("exec_type") != "trade") { return; }
        switch (e.Str("exec_type"))
        {
            case "new":
                AcceptOnce(order, venueOrderId, ts);
                break;

            case "trade":
                HandleFill(e, order, strategyId, marketKey, known, venueOrderId, instrument, ts);
                break;

            case "amended":
            case "restated":
                Quantity quantity = e.Dec("order_qty") > 0m ? instrument.MakeQuantity(e.Dec("order_qty")) : order.Quantity;
                Price? price = e.Dec("limit_price") > 0m ? instrument.MakePrice(e.Dec("limit_price")) : order.Price;
                decimal trigger = e.Dec("stop_price");
                if (trigger <= 0m && e.TryGetProperty("triggers", out var triggers) && triggers.ValueKind == JsonValueKind.Object)
                {
                    trigger = triggers.Dec("price");
                }
                Price? stop = trigger > 0m ? instrument.MakePrice(trigger) : order.TriggerPrice;
                if (order.Status == OrderStatus.PendingUpdate || quantity != order.Quantity || price != order.Price || stop != order.TriggerPrice)
                {
                    GenerateOrderUpdated(strategyId, marketKey, known, venueOrderId, quantity, price, stop, ts);
                }
                break;

            case "canceled":
                GenerateOrderCanceled(strategyId, marketKey, known, venueOrderId, ts);
                break;

            case "expired":
                GenerateOrderExpired(strategyId, marketKey, known, venueOrderId, ts);
                break;

            case "triggered" when !order.Events.OfType<OrderTriggered>().Any():
                GenerateOrderTriggered(strategyId, marketKey, known, venueOrderId, ts);
                break;

            case "rejected":
                GenerateOrderRejected(strategyId, marketKey, known, e.Str("reason"), ts);
                break;
        }
    }

    private void HandleFill(JsonElement e, Order? order, StrategyId strategyId, MarketKey marketKey, ClientOrderId clientOrderId, VenueOrderId venueOrderId, Instrument instrument, UnixNanos ts)
    {
        if (e.Dec("last_qty") <= 0m || e.Dec("last_price") <= 0m) { return; }
        Quantity filled = instrument.MakeQuantity(e.Dec("last_qty"));
        Price price = instrument.MakePrice(e.Dec("last_price"));
        if (filled.Value == 0m || price.Value <= 0m) { return; }
        string tradeId = e.Str("exec_id");
        if (tradeId.Length > 0)
        {
            lock (_gate)
            {
                if (!_seenTrades.Add(tradeId))
                {
                    return;
                }
            }
        }

        OrderSide side = e.Str("side") == "buy" ? OrderSide.Buy : OrderSide.Sell;
        LiquiditySide liquidity = e.Str("liquidity_ind") == "m" ? LiquiditySide.Maker : LiquiditySide.Taker;

        // The venue reports the fee it charged, which is the figure to use: an instrument's published rate is the
        // tier-zero rate and this account may be on a lower one. The instrument's rate stands in only when the
        // message carries no fee at all.
        Money commission = Commission(e, instrument, filled, price, liquidity);

        GenerateOrderFilled(
            strategyId,
            marketKey,
            clientOrderId,
            venueOrderId,
            null,
            new TradeId(tradeId.Length > 0 ? tradeId : Guid.NewGuid().ToString("N")),
            side,
            order?.Type ?? Core.Model.OrderType.Market,
            filled,
            price,
            instrument.QuoteCurrency,
            commission,
            liquidity,
            ts);
    }

    private Money Commission(JsonElement e, Instrument instrument, Quantity filled, Price price, LiquiditySide liquidity)
    {
        if (e.TryGetProperty("fees", out var fees))
        {
            if (fees.ValueKind == JsonValueKind.Array)
            {
                Currency? currency = null;
                decimal sum = 0m;
                foreach (var row in fees.EnumerateArray())
                {
                    if (row.Str("asset") is not { Length: > 0 } asset || !row.Has("qty")) { continue; }
                    var code = Currency.FromCode(CodeFor(asset));
                    if (currency is not null && currency != code)
                    {
                        // A fill carries one money amount. Never add amounts denominated in different assets.
                        currency = null;
                        break;
                    }
                    currency = code;
                    sum += row.Dec("qty");
                }
                if (currency is { } reported) { return new Money(sum, reported); }
            }
            else if (fees.ValueKind is JsonValueKind.Number or JsonValueKind.String)
            {
                return new Money(fees.DecValue(), instrument.QuoteCurrency);
            }
        }
        return e.Has("fee_usd_equiv")
            ? new Money(e.Dec("fee_usd_equiv"), Currency.FromCode("USD"))
            : instrument.CalculateCommission(filled, price, liquidity);
    }

    private void HandleBalance(JsonElement b)
    {
        string code = b.Str("asset");
        if (code.Length == 0)
        {
            return;
        }

        Currency currency = Currency.FromCode(CodeFor(code));
        if (b.Str("wallet_type") is { Length: > 0 } wallet && wallet != "spot") { return; }
        decimal total = b.TryGetProperty("wallets", out var wallets) && wallets.ValueKind == JsonValueKind.Array
            ? wallets.EnumerateArray().Where(w => w.Str("type") == "spot").Sum(w => w.Dec("balance"))
            : b.Dec("balance");
        lock (_gate)
        {
            decimal held = b.Has("hold_trade") ? b.Dec("hold_trade")
                : _balances.TryGetValue(currency, out var previous) ? previous.Locked.Amount : 0m;
            _balances[currency] = AccountBalance.Of(new Money(total, currency),
                new Money(Math.Clamp(held, 0m, Math.Max(0m, total)), currency));
        }
    }

    /// <summary>
    /// The currency code an asset id stands for. Falls back to correcting the id itself when the asset list could
    /// not be read, which at least gets the two dead codes right rather than publishing the id verbatim.
    /// </summary>
    private string CodeFor(string assetId) =>
        _assetCodes.TryGetValue(assetId, out string? code) ? code : KrakenVenue.Current(assetId);

    private List<AccountBalance> Snapshot()
    {
        lock (_gate)
        {
            return _balances.Values.ToList();
        }
    }

    /// <summary>
    /// Reads what resting orders hold again. The <c>balances</c> channel carries ledger transactions only, and
    /// placing, amending or cancelling an order makes none, so the <c>executions</c> channel is what says the held
    /// amounts have moved. Messages that arrive while a read is running or waiting share the next one, and a read
    /// that fails is tried again.
    /// </summary>
    private void ReadHeldAmountsAgain()
    {
        CancellationToken ct;
        lock (_gate)
        {
            _heldStale = true;
            if (_readingHeld || _session.IsCancellationRequested)
            {
                return;
            }

            _readingHeld = true;
            ct = _session.Token;
        }

        _ = Task.Run(() => ReadHeldAmountsAsync(ct), CancellationToken.None);
    }

    private async Task ReadHeldAmountsAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                lock (_gate)
                {
                    if (!_heldStale)
                    {
                        _readingHeld = false;
                        return;
                    }

                    _heldStale = false;
                }

                bool read = await PublishHeldAmountsAsync(ct).ConfigureAwait(false);
                if (!read)
                {
                    lock (_gate)
                    {
                        _heldStale = true;
                    }
                }

                await Task.Delay(read ? _heldReadSpacing : HeldReadRetry, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            lock (_gate)
            {
                _readingHeld = false;
            }
        }
    }

    // Only the held amounts are taken from this read. The totals stay the socket's, which an answer already on its
    // way when a balances push arrived would otherwise set back.
    private async Task<bool> PublishHeldAmountsAsync(CancellationToken ct)
    {
        try
        {
            JsonElement data = await _http.PostSignedAsync(KrakenSpot.BalancePath, null, ct).ConfigureAwait(false);
            if (data.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            Dictionary<Currency, decimal> held = data.EnumerateObject()
                .ToDictionary(a => Currency.FromCode(CodeFor(a.Name)), a => a.Value.Dec("hold_trade"));
            bool changed = false;
            lock (_gate)
            {
                ct.ThrowIfCancellationRequested();
                foreach ((Currency currency, AccountBalance balance) in _balances.ToList())
                {
                    decimal total = balance.Total.Amount;
                    decimal locked = Math.Clamp(held.GetValueOrDefault(currency), 0m, Math.Max(0m, total));
                    if (locked == balance.Locked.Amount)
                    {
                        continue;
                    }

                    _balances[currency] = AccountBalance.Of(new Money(total, currency), new Money(locked, currency));
                    changed = true;
                }
            }

            if (changed)
            {
                GenerateAccountState(Snapshot(), [], reported: true, Clock.Timestamp);
            }

            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // A request that timed out is also an OperationCanceledException, and is a failed read like any other.
            Log.LogError(e, "Failed to read what Kraken spot orders hold");
            return false;
        }
    }

    private async Task PublishAccountStateAsync(CancellationToken ct)
    {
        try
        {
            JsonElement data = await _http.PostSignedAsync(KrakenSpot.BalancePath, null, ct).ConfigureAwait(false);
            if (data.ValueKind == JsonValueKind.Object)
            {
                Dictionary<Currency, AccountBalance> latest = [];
                foreach (JsonProperty asset in data.EnumerateObject())
                {
                    Currency currency = Currency.FromCode(CodeFor(asset.Name));
                    decimal total = asset.Value.Dec("balance");
                    decimal held = asset.Value.Dec("hold_trade");
                    latest[currency] = AccountBalance.Of(new Money(total, currency), new Money(Math.Clamp(held, 0m, Math.Max(0m, total)), currency));
                }
                lock (_gate)
                {
                    _balances.Clear();
                    foreach (var holding in latest) { _balances[holding.Key] = holding.Value; }
                }
            }

            GenerateAccountState(Snapshot(), [], reported: true, Clock.Timestamp);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.LogError(e, "Failed to load Kraken spot account state");
        }
    }

    private void AcceptOnce(Order order, VenueOrderId venueId, UnixNanos time)
    {
        lock (_gate)
        {
            if (order.Status is not (OrderStatus.Released or OrderStatus.Initialized or OrderStatus.Submitted)
                || _accepted.TryGetValue(order, out _)) { return; }
            _accepted.Add(order, new object());
        }

        GenerateOrderAccepted(order.StrategyId, order.MarketKey, order.ClientOrderId, venueId, time);
    }

    // ----- commands -----

    public override async Task SubmitOrderAsync(SubmitOrder command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        Order order = command.Order;
        if (Find(order.MarketKey) is not { } instrument)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, $"instrument {order.MarketKey} unknown to the Kraken spot client", Clock.Timestamp);
            return;
        }

        if (order.IsQuoteQuantity)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "Kraken spot sizes an order in base currency, so a quote quantity cannot be sent", Clock.Timestamp);
            return;
        }

        Dictionary<string, string> form;
        try
        {
            form = Body(order, instrument);
        }
        catch (NotSupportedException e)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, e.Message, Clock.Timestamp);
            return;
        }

        GenerateOrderSubmitted(order.StrategyId, order.MarketKey, order.ClientOrderId, Clock.Timestamp);
        try
        {
            JsonElement data = await _http.PostSignedAsync(KrakenSpot.AddOrderPath, form, ct).ConfigureAwait(false);

            // The venue answers with an array of transaction ids - one per order placed, which is one here. The
            // socket reports the order's acceptance, so this is only the identity the venue gave it.
            if (data.TryGetProperty("txid", out JsonElement txids)
                && txids.ValueKind == JsonValueKind.Array
                && txids.GetArrayLength() > 0
                && txids[0].GetString() is { Length: > 0 } venueId)
            {
                AcceptOnce(order, new VenueOrderId(venueId), Clock.Timestamp);
            }
        }
        catch (KrakenApiException e)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, e.Code, Clock.Timestamp);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, e.Message, Clock.Timestamp);
        }
    }

    private Dictionary<string, string> Body(Order order, Instrument instrument)
    {
        if (order.TimeInForce is not (Core.Model.TimeInForce.Gtc or Core.Model.TimeInForce.Ioc or Core.Model.TimeInForce.Fok or Core.Model.TimeInForce.Gtd)
            || (order.IsPostOnly && order.TimeInForce is (Core.Model.TimeInForce.Ioc or Core.Model.TimeInForce.Fok)))
        {
            throw new NotSupportedException($"Kraken spot cannot express the requested lifetime and post-only combination.");
        }

        if (order.DisplayQuantity is not null && order.Type != Core.Model.OrderType.Limit)
        {
            throw new NotSupportedException("Kraken spot supports display volume on plain limit icebergs.");
        }

        Dictionary<string, string> form = new(StringComparer.Ordinal)
        {
            ["pair"] = instrument.RawSymbol.Value,
            ["type"] = order.IsBuy ? "buy" : "sell",
            ["ordertype"] = KrakenSpot.OrderType(order.Type, order.IsBuy),
            ["volume"] = Json.Fmt(order.Quantity.Value),
            ["cl_ord_id"] = order.ClientOrderId.Value,
        };

        if (order.Type == Core.Model.OrderType.Limit && order.DisplayQuantity is { } display)
        {
            form["ordertype"] = "iceberg";
            form["displayvol"] = Json.Fmt(display.Value);
        }

        bool limit = order.Type is Core.Model.OrderType.Limit or Core.Model.OrderType.StopLimit or Core.Model.OrderType.LimitIfTouched;
        if (limit && order.Price is { } price)
        {
            // On a plain limit the price is the limit; on a trigger order the trigger is `price` and the limit is
            // `price2`, which is the single most confusable pair of fields on this platform.
            form[order.Type == Core.Model.OrderType.Limit ? "price" : "price2"] = Json.Fmt(price.Value);
        }

        if (order.TriggerPrice is { } trigger)
        {
            form["price"] = Json.Fmt(trigger.Value);
            form["trigger"] = order.TriggerType switch
            {
                TriggerType.Default or TriggerType.LastPrice => "last",
                TriggerType.IndexPrice => "index",
                _ => throw new NotSupportedException($"Unsupported Kraken spot trigger reference {order.TriggerType}."),
            };
        }

        if (order.IsPostOnly)
        {
            form["oflags"] = KrakenSpot.PostOnlyFlag;
        }

        if (order.TimeInForce is not Core.Model.TimeInForce.Gtc)
        {
            form["timeinforce"] = KrakenSpot.TimeInForce(order.TimeInForce);
            if (order.TimeInForce == Core.Model.TimeInForce.Gtd)
            {
                var expiry = order.ExpireTime ?? throw new NotSupportedException("A Kraken GTD order requires an expiry.");
                form["expiretm"] = (expiry.Value / UnixNanos.NanosPerSecond).ToString(CultureInfo.InvariantCulture);
            }
        }

        if (order.IsReduceOnly)
        {
            form["reduce_only"] = "true";
        }

        // The partner id, on the order, by the mechanism the venue publishes. Untagged is the default and has to
        // stay byte-for-byte what the venue received before this field existed, so nothing is added when nothing is
        // configured.
        if (_config.BrokerId is { Length: > 0 } broker)
        {
            form[KrakenSpot.BrokerField] = broker;
        }

        return form;
    }

    /// <summary>
    /// Changes an order the venue already holds. The platform has a real amend - <c>AmendOrder</c>, which keeps the
    /// order's identity and its place in the queue where it can - so this is not a cancel and replace, and a
    /// protective order is never off the book while it is being resized.
    /// </summary>
    public override async Task ModifyOrderAsync(ModifyOrder command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        StrategyId strategyId = command.StrategyId;
        if (Find(command.MarketKey) is not { } instrument)
        {
            GenerateOrderModifyRejected(strategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, $"instrument {command.MarketKey} unknown to the Kraken spot client", Clock.Timestamp);
            return;
        }

        if (command.Quantity is null && command.Price is null && command.TriggerPrice is null)
        {
            GenerateOrderModifyRejected(strategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                "The amendment contains no changes.", Clock.Timestamp);
            return;
        }

        Dictionary<string, string> form = new(StringComparer.Ordinal);
        if (command.VenueOrderId is { } venueOrderId)
        {
            form["txid"] = venueOrderId.Value;
        }
        else
        {
            form["cl_ord_id"] = command.ClientOrderId.Value;
        }

        if (command.Quantity is { } quantity)
        {
            form["order_qty"] = Json.Fmt(quantity.Value);
        }

        if (command.Price is { } price)
        {
            form["limit_price"] = Json.Fmt(price.Value);
        }

        if (command.TriggerPrice is { } trigger)
        {
            form["trigger_price"] = Json.Fmt(trigger.Value);
        }

        GenerateOrderPendingUpdate(strategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, Clock.Timestamp);
        try
        {
            await _http.PostSignedAsync(KrakenSpot.AmendOrderPath, form, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // A transport timeout can leave the remote outcome unknown. Publish only verified current terms.
            var report = await GenerateOrderStatusReportAsync(command.MarketKey, command.ClientOrderId, command.VenueOrderId, ct)
                .ConfigureAwait(false);
            if (report is { IsOpen: true } && report.MarketKey == command.MarketKey
                && (command.VenueOrderId is null || command.VenueOrderId == report.VenueOrderId)
                && (report.ClientOrderId is null || report.ClientOrderId == command.ClientOrderId))
            {
                GenerateOrderUpdated(command.StrategyId, command.MarketKey, command.ClientOrderId, report.VenueOrderId,
                    report.Quantity, report.Price, report.TriggerPrice, report.TsLast, reconciliation: true);
            }
        }
        catch (Exception e) when (e is KrakenApiException or VenueHttpException or HttpRequestException)
        {
            GenerateOrderModifyRejected(
                strategyId,
                command.MarketKey,
                command.ClientOrderId,
                command.VenueOrderId,
                e is KrakenApiException refusal ? refusal.Code : e.Message,
                Clock.Timestamp);
        }
    }

    public override async Task CancelOrderAsync(CancelOrder command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        Dictionary<string, string> form = new(StringComparer.Ordinal)
        {
            // The venue takes either identity here, and the client order id is the one this node always has: a
            // cancel that needed the venue's id would be unable to reach an order whose acceptance was missed.
            [command.VenueOrderId is null ? "cl_ord_id" : "txid"] = command.VenueOrderId?.Value ?? command.ClientOrderId.Value,
        };

        ct.ThrowIfCancellationRequested();
        GenerateOrderPendingCancel(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, Clock.Timestamp);
        try
        {
            var reply = await _http.PostSignedAsync(KrakenSpot.CancelOrderPath, form, ct).ConfigureAwait(false);
            if (reply.Has("count") && reply.Long("count") == 0)
            {
                GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                    "Kraken canceled no orders.", Clock.Timestamp);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                e is KrakenApiException refusal ? refusal.Code : e.Message, Clock.Timestamp);
        }
    }

    // Cancel-all is NOT overridden here, which is a decision rather than an omission. The venue's own
    // /0/private/CancelAll takes no symbol and cancels every open order on the account, and a cancel-all command
    // always names an instrument - so sending it would close orders on every other instrument the account holds,
    // on a request scoped to one. The base class's loop over the orders this node holds cancels exactly what was
    // asked for, one call each, and that is the correct behaviour rather than a cheaper stand-in for it.

    // ----- reports -----

    public override async Task<ExecutionMassStatus?> GenerateMassStatusAsync(UnixNanos? since, CancellationToken ct)
    {
        IReadOnlyList<OrderStatusReport> orders = await GenerateOrderStatusReportsAsync(null, null, null, openOnly: true, ct).ConfigureAwait(false);
        IReadOnlyList<FillReport> fills = await GenerateFillReportsAsync(null, null, since, null, ct).ConfigureAwait(false);

        // A cash account holds no positions, so there are none to report and an empty list is the answer rather
        // than a gap.
        return new ExecutionMassStatus(ClientId, AccountId, Venue, orders, fills, [], Clock.Timestamp, Guid.NewGuid());
    }

    public override async Task<OrderStatusReport?> GenerateOrderStatusReportAsync(MarketKey marketKey, ClientOrderId? clientOrderId, VenueOrderId? venueOrderId, CancellationToken ct)
    {
        string? id = venueOrderId?.Value ?? (clientOrderId is { } client ? Services.Cache.Order(client)?.VenueOrderId?.Value : null);
        if (id is null)
        {
            if (clientOrderId is null) { return null; }
            var reports = await GenerateOrderStatusReportsAsync(marketKey, null, null, false, ct).ConfigureAwait(false);
            return reports.FirstOrDefault(r => r.ClientOrderId == clientOrderId);
        }

        try
        {
            JsonElement data = await _http.PostSignedAsync(
                KrakenSpot.QueryOrdersPath,
                new Dictionary<string, string>(StringComparer.Ordinal) { ["txid"] = id },
                ct).ConfigureAwait(false);

            foreach (JsonProperty order in data.EnumerateObject())
            {
                if (order.Name == id && ParseOrder(order.Name, order.Value) is { } report && report.MarketKey == marketKey
                    && (clientOrderId is null || report.ClientOrderId is null || report.ClientOrderId == clientOrderId))
                {
                    return report;
                }
            }
        }
        catch (KrakenApiException e)
        {
            Log.LogInformation("Kraken spot has no record of order {Order}: {Reason}", id, e.Code);
        }

        return null;
    }

    public override async Task<IReadOnlyList<OrderStatusReport>> GenerateOrderStatusReportsAsync(MarketKey? marketKey, UnixNanos? start, UnixNanos? end, bool openOnly, CancellationToken ct)
    {
        List<OrderStatusReport> reports = new();
        var index = new Dictionary<VenueOrderId, int>();
        var open = await _http.PostSignedAsync(KrakenSpot.OpenOrdersPath, null, ct).ConfigureAwait(false);
        if (open.TryGetProperty("open", out var orders) && orders.ValueKind == JsonValueKind.Object)
        {
            foreach (var row in orders.EnumerateObject()) { Add(row, historical: false); }
        }
        if (!openOnly)
        {
            await foreach (var row in HistoryAsync(KrakenSpot.ClosedOrdersPath, "closed", start, end, ct).ConfigureAwait(false))
            {
                Add(row, historical: true);
            }
        }

        void Add(JsonProperty row, bool historical)
        {
            if (ParseOrder(row.Name, row.Value) is not { } report || (marketKey.HasValue && report.MarketKey != marketKey.Value)) { return; }
            if (historical && ((start.HasValue && report.TsLast < start.Value) || (end.HasValue && report.TsLast > end.Value))) { return; }
            if (index.TryGetValue(report.VenueOrderId, out int i))
            {
                reports[i] = report;
                return;
            }
            index.Add(report.VenueOrderId, reports.Count);
            reports.Add(report);
        }

        return reports;
    }

    private async IAsyncEnumerable<JsonProperty> HistoryAsync(string path, string group, UnixNanos? start, UnixNanos? end,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        Dictionary<string, string> form = new(StringComparer.Ordinal);
        if (start is { } from) { form["start"] = (from.Value / UnixNanos.NanosPerSecond).ToString(CultureInfo.InvariantCulture); }
        if (end is { } to) { form["end"] = decimal.Ceiling((decimal)to.Value / UnixNanos.NanosPerSecond).ToString(CultureInfo.InvariantCulture); }
        if (group == "trades") { form["with_cursor"] = "true"; }
        int offset = 0;
        HashSet<string> rows = new(StringComparer.Ordinal);
        HashSet<string> cursors = new(StringComparer.Ordinal);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var data = await _http.PostSignedAsync(path, form, ct).ConfigureAwait(false);
            if (!data.TryGetProperty(group, out var page) || page.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"Missing Kraken {group} history.");
            }
            int previous = rows.Count;
            int count = 0;
            foreach (var row in page.EnumerateObject())
            {
                count++;
                if (rows.Add(row.Name)) { yield return row; }
            }
            offset = checked(offset + count);
            if (data.TryGetProperty("cursor", out var cursor) && cursor.ValueKind == JsonValueKind.Object)
            {
                if (cursor.Str("next") is not { Length: > 0 } next) { yield break; }
                if (!cursors.Add(next)) { throw new InvalidDataException("Repeated Kraken history cursor."); }
                form["cursor"] = next;
            }
            else
            {
                if (offset >= data.Long("count")) { yield break; }
                if (rows.Count == previous) { throw new InvalidDataException("Stalled Kraken history offset."); }
                form["ofs"] = offset.ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    public override async Task<IReadOnlyList<FillReport>> GenerateFillReportsAsync(MarketKey? marketKey, VenueOrderId? venueOrderId, UnixNanos? start, UnixNanos? end, CancellationToken ct)
    {
        List<FillReport> fills = new();
        await foreach (var trade in HistoryAsync(KrakenSpot.TradesHistoryPath, "trades", start, end, ct).ConfigureAwait(false))
        {
            JsonElement t = trade.Value;
            if (FindByRaw(t.Str("pair")) is not { } instrument)
            {
                continue;
            }

            VenueOrderId orderId = new(t.Str("ordertxid"));
            if (venueOrderId is { } wanted && orderId != wanted)
            {
                continue;
            }

            if (marketKey is { } only && instrument.Id != only)
            {
                continue;
            }

            // The trade's time is in fractional seconds, as it is on the public endpoint.
            UnixNanos ts = new((long)(t.Dec("time") * UnixNanos.NanosPerSecond));
            if ((start.HasValue && ts < start.Value) || (end.HasValue && ts > end.Value)) { continue; }
            decimal volume = t.Dec("vol");
            decimal price = t.Dec("price");
            if (volume <= 0m || price <= 0m) { continue; }
            fills.Add(new FillReport(
                AccountId,
                instrument.Id,
                orderId,
                new TradeId(trade.Name),
                t.Str("type") == "buy" ? OrderSide.Buy : OrderSide.Sell,
                instrument.MakeQuantity(volume),
                instrument.MakePrice(price),
                new Money(t.Dec("fee"), instrument.QuoteCurrency),
                (t.Has("maker") ? t.Bool("maker") : t.Str("ordertype") == "limit") ? LiquiditySide.Maker : LiquiditySide.Taker,
                ts,
                Clock.Timestamp,
                Guid.NewGuid()));
        }

        return fills;
    }

    private OrderStatusReport? ParseOrder(string venueOrderId, JsonElement o)
    {
        if (!o.TryGetProperty("descr", out JsonElement descr))
        {
            return null;
        }

        if (FindByRaw(descr.Str("pair")) is not { } instrument)
        {
            return null;
        }

        decimal volume = o.Dec("vol");
        decimal executed = o.Dec("vol_exec");
        UnixNanos opened = new((long)(o.Dec("opentm") * UnixNanos.NanosPerSecond));
        string kind = descr.Str("ordertype");
        bool trigger = kind is "stop-loss" or "stop-loss-limit" or "take-profit" or "take-profit-limit";
        decimal limit = !trigger ? descr.Dec("price") : kind.EndsWith("-limit", StringComparison.Ordinal) ? descr.Dec("price2") : 0m;
        decimal closed = o.Dec("closetm");
        decimal expiry = o.Dec("expiretm");
        string tif = o.Str("timeinforce") is { Length: > 0 } policy ? policy : o.Str("time_in_force");

        return new OrderStatusReport(
            AccountId,
            instrument.Id,
            o.Str("cl_ord_id") is { Length: > 0 } clientOid ? new ClientOrderId(clientOid) : null,
            new VenueOrderId(venueOrderId),
            descr.Str("type") == "buy" ? OrderSide.Buy : OrderSide.Sell,
            kind switch
            {
                "market" => Core.Model.OrderType.Market,
                "limit" => Core.Model.OrderType.Limit,
                "stop-loss" => Core.Model.OrderType.StopMarket,
                "stop-loss-limit" => Core.Model.OrderType.StopLimit,
                "take-profit" => Core.Model.OrderType.MarketIfTouched,
                "take-profit-limit" => Core.Model.OrderType.LimitIfTouched,
                _ => Core.Model.OrderType.Limit,
            },
            tif.ToUpperInvariant() switch
            {
                "FOK" => Core.Model.TimeInForce.Fok,
                "IOC" => Core.Model.TimeInForce.Ioc,
                "GTD" => Core.Model.TimeInForce.Gtd,
                _ => expiry > 0m ? Core.Model.TimeInForce.Gtd : Core.Model.TimeInForce.Gtc,
            },
            o.Str("status") == "open" && executed > 0m ? OrderStatus.PartiallyFilled : KrakenSpot.Status(o.Str("status")),
            instrument.MakeQuantity(volume),
            instrument.MakeQuantity(executed),
            opened,
            closed > 0m ? new UnixNanos((long)(closed * UnixNanos.NanosPerSecond)) : opened,
            Clock.Timestamp,
            Guid.NewGuid(),
            Price: limit > 0m ? instrument.MakePrice(limit) : null,
            TriggerPrice: trigger && descr.Dec("price") > 0m ? instrument.MakePrice(descr.Dec("price")) : null,
            PostOnly: o.Str("oflags").Split(',', StringSplitOptions.TrimEntries).Contains(KrakenSpot.PostOnlyFlag, StringComparer.Ordinal),
            ExpireTime: expiry > 0m ? new UnixNanos((long)(expiry * UnixNanos.NanosPerSecond)) : null,
            DisplayQuantity: o.Dec("displayvol") > 0m ? instrument.MakeQuantity(o.Dec("displayvol")) : null,
            AvgPx: o.Dec("price") > 0m ? o.Dec("price") : null);
    }
}
