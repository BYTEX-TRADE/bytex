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

namespace Bytex.Adapters.Bitget;

/// <summary>
/// How a derivative position is margined on this venue, which its order endpoint demands on every order rather than
/// taking from the account.
/// <para>
/// It is configuration rather than something read off the account because the venue makes it a property of the ORDER:
/// <c>marginMode</c> is required by place-order, so a client that did not know it could not place one at all. And the
/// two modes differ in a way that reaches the leverage: crossed margin holds one leverage for a contract, and isolated
/// margin holds one per side.
/// </para>
/// </summary>
public enum BitgetMarginMode
{
    /// <summary>
    /// One pool of collateral behind every position, and one leverage per contract. The default, because it is the
    /// mode in which a single configured leverage means exactly one thing.
    /// </summary>
    Crossed,

    /// <summary>
    /// Collateral and leverage per position. The venue takes the leverage per side here, so a single configured figure
    /// is applied to both sides.
    /// </summary>
    Isolated,
}

/// <summary>
/// Order routing and execution reporting for one Bitget account, in whichever family the configuration names.
/// <para>
/// One client for all three families, because the shape of an order is the same in all of them and only the path and
/// a handful of required fields change: the derivative endpoints want a product type, a margin mode and a margin coin
/// that spot has no concept of, and spot has a cancel-and-replace where the derivatives have a true amend.
/// </para>
/// <para>
/// Everything below this line that touches a private endpoint is written from the venue's published interface and is
/// UNVERIFIED against a real account: this adapter was built without a key, and the venue checks the key before
/// anything else, so no signed request can be made to answer even the question of whether a field is named right. The
/// public half - the catalogs, the candles, the funding, the tiers, the stream - was measured against the live venue
/// and the constants that came out of that say so where they are declared. What is here is therefore held to the
/// venue's interface by tests against a recorded stub, which proves the requests this client builds and not that the
/// venue accepts them.
/// </para>
/// </summary>
public sealed class BitgetExecutionClient : ExecutionClientBase
{
    // Where an order goes. Spot and the derivatives are different paths on one host; their bodies differ as well.
    private const string SpotPlaceOrderPath = "/api/v2/spot/trade/place-order";
    private const string SpotCancelOrderPath = "/api/v2/spot/trade/cancel-order";
    private const string SpotCancelReplacePath = "/api/v2/spot/trade/cancel-replace-order";
    private const string SpotOrderInfoPath = "/api/v2/spot/trade/orderInfo";
    private const string SpotOpenOrdersPath = "/api/v2/spot/trade/unfilled-orders";
    private const string SpotOrderHistoryPath = "/api/v2/spot/trade/history-orders";
    private const string SpotFillsPath = "/api/v2/spot/trade/fills";
    private const string SpotAssetsPath = "/api/v2/spot/account/assets";

    private const string FuturesPlaceOrderPath = "/api/v2/mix/order/place-order";
    private const string FuturesModifyOrderPath = "/api/v2/mix/order/modify-order";
    private const string FuturesCancelOrderPath = "/api/v2/mix/order/cancel-order";
    private const string FuturesOrderDetailPath = "/api/v2/mix/order/detail";
    private const string FuturesOpenOrdersPath = "/api/v2/mix/order/orders-pending";
    private const string FuturesOrderHistoryPath = "/api/v2/mix/order/orders-history";
    private const string FuturesFillsPath = "/api/v2/mix/order/fills";
    private const string FuturesPositionsPath = "/api/v2/mix/position/all-position";
    private const string FuturesAccountsPath = "/api/v2/mix/account/accounts";

    /// <summary>
    /// The venue's name for "every instrument of this account" in a private subscription. The private channels are
    /// subscribed once for the whole account rather than per instrument, which is what makes a node see an order it
    /// did not place.
    /// </summary>
    private const string EveryInstrument = "default";

    /// <summary>The venue's name for "every currency of this account" in the balance subscription.</summary>
    private const string EveryCoin = "default";

    /// <summary>The private channel that carries an order's life.</summary>
    private const string OrdersChannel = "orders";

    /// <summary>The private channel that carries balances.</summary>
    private const string AccountChannel = "account";

    /// <summary>The private channel that carries positions. The derivative families only.</summary>
    private const string PositionsChannel = "positions";

    /// <summary>
    /// What the websocket login signs, as the venue documents it: a timestamp in SECONDS, the method, and this path.
    /// The path is not one that exists over REST - nothing is fetched from it - so it is a constant of the login and
    /// not an endpoint.
    /// </summary>
    private const string LoginPath = "/user/verify";

    /// <summary>The method the login signature names, which is a constant of the signature and not a request.</summary>
    private const string LoginMethod = "GET";

    /// <summary>The code a successful login answers with. The venue sends it as a string rather than a number.</summary>
    private const string LoginOk = "0";

    private readonly BitgetExecutionClientConfig _config;
    private readonly BitgetHttp _http;
    private readonly BitgetInstrumentProvider _instruments;
    private readonly BitgetCredentials _credentials;
    private readonly HashSet<string> _seenTrades = new(StringComparer.Ordinal);
    private readonly Dictionary<ClientOrderId, string> _spotIds = [];
    private readonly Dictionary<ClientOrderId, Replacement> _replacing = [];

    private enum ReplacementOutcome
    {
        ConfirmedNewLeg,
        ConfirmedClosed,
        ConfirmedRefused,
        Unresolved,
    }

    // A canceled event for the previous leg can arrive before the HTTP acknowledgement.
    private sealed record Replacement(string Previous, string Next)
    {
        public JsonElement? Cancellation { get; set; }
        public TaskCompletionSource<ReplacementOutcome> Outcome { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly Dictionary<Currency, AccountBalance> _balances = [];
    private decimal? _appliedLeverage;
    private readonly object _gate = new();
    private WebSocketClient? _ws;

    public BitgetExecutionClient(ClientId clientId, BitgetExecutionClientConfig config, TradingRuntimeServices services)
        : base(
            clientId,
            BitgetVenue.Venue,
            new AccountId($"{BitgetVenue.Venue}-{BitgetVenue.Market(config)}"),
            config.ProductType == BitgetProductType.Spot ? AccountType.Cash : AccountType.Margin,
            null,
            OmsType.Netting,
            services)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        if (_config.ProductType == BitgetProductType.Spot && _config.TradingMode == BitgetTradingMode.Demo)
        {
            throw new ArgumentException(
                "Bitget has no demo spot market - it lists no S-prefixed spot pair - so a demo spot client would have "
                + "nothing to trade. Demo exists for the perpetual product types only.",
                nameof(config));
        }

        _credentials = BitgetVenue.Credentials(config);
        _http = new BitgetHttp(config, Log, requireCredentials: true, config.BrokerId);
        _instruments = new BitgetInstrumentProvider(_http, config.InstrumentProvider, Log);
    }

    public BitgetInstrumentProvider Instruments => _instruments;

    /// <summary>What the venue calls this family, which every derivative request carries as its product type.</summary>
    private string Market => _http.Market;

    private bool IsFutures => BitgetVenue.IsFutures(_config);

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
        await PublishAccountStateAsync(ct).ConfigureAwait(false);

        _ws = new WebSocketClient(
            new WebSocketClientConfig
            {
                Url = new Uri(BitgetVenue.WsPrivate(_config)),
                PingMessage = BitgetVenue.PingMessage,
                PingInterval = BitgetVenue.PingInterval,
            },
            Log)
        {
            OnText = HandleMessageAsync,
            OnConnected = isReconnect =>
            {
                Login();
                if (isReconnect)
                {
                    // The drop marked the client disconnected and the socket reconnects by itself: say so, or the
                    // mark stays for the life of the node while orders and fills flow.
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

    /// <summary>
    /// Signs in on the private stream. The timestamp is in SECONDS here where every REST request signs one in
    /// milliseconds, which is the venue's own inconsistency and not a choice.
    /// </summary>
    private void Login()
    {
        string timestamp = _http.NowSeconds().ToString(CultureInfo.InvariantCulture);
        string signature = HmacSigner.Sha256Base64(_credentials.Secret, timestamp + LoginMethod + LoginPath);
        _ws?.SendText(JsonSerializer.Serialize(new
        {
            op = "login",
            args = new[]
            {
                new
                {
                    apiKey = _credentials.Key,
                    passphrase = _credentials.Passphrase,
                    timestamp,
                    sign = signature,
                },
            },
        }));
    }

    /// <summary>
    /// The private channels this client needs: its orders, its balances, and on the derivative families its positions.
    /// <para>
    /// Fills come from the orders channel rather than from the venue's separate fill channel. One channel carrying the
    /// whole of an order's life cannot be missing while orders arrive at all, where a second channel that quietly
    /// delivered nothing would lose every fill and open no position - and the orders channel carries the fill price,
    /// the filled size, the trade id and the fee, which is everything a fill needs.
    /// </para>
    /// </summary>
    private void Subscribe()
    {
        List<object> args =
        [
            new { instType = Market, channel = OrdersChannel, instId = EveryInstrument },
            new { instType = Market, channel = AccountChannel, coin = EveryCoin },
        ];

        if (IsFutures)
        {
            args.Add(new { instType = Market, channel = PositionsChannel, instId = EveryInstrument });
        }

        _ws?.SendText(JsonSerializer.Serialize(new { op = "subscribe", args }));
    }

    // ----- the private stream -----

    private Task HandleMessageAsync(string text)
    {
        if (string.Equals(text, BitgetVenue.PongMessage, StringComparison.Ordinal))
        {
            return Task.CompletedTask;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            if (root.Has("event"))
            {
                HandleEvent(root);
                return Task.CompletedTask;
            }

            if (!root.Has("arg") || !root.Has("data"))
            {
                return Task.CompletedTask;
            }

            string channel = root.GetProperty("arg").Str("channel");
            JsonElement data = root.GetProperty("data");
            switch (channel)
            {
                case OrdersChannel:
                    foreach (JsonElement order in data.EnumerateArray())
                    {
                        HandleOrderUpdate(order);
                    }

                    break;
                case AccountChannel:
                    HandleBalances(data, root.Has("ts") ? root.Ms("ts") : Clock.Timestamp, root.Str("action") == "snapshot");
                    break;
                case PositionsChannel:
                    foreach (JsonElement position in data.EnumerateArray())
                    {
                        Log.LogDebug(
                            "Bitget position {Symbol}: {Side} {Size}",
                            position.Str("instId"),
                            position.Str("holdSide"),
                            position.Str("total"));
                    }

                    break;
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            Log.LogWarning(e, "Bitget: unreadable private stream message {Text}", LogText.Truncate(text, LogText.MaxMessageLength));
        }

        return Task.CompletedTask;
    }

    private void HandleEvent(JsonElement root)
    {
        string name = root.Str("event");
        if (!string.Equals(name, "login", StringComparison.Ordinal))
        {
            if (string.Equals(name, "error", StringComparison.Ordinal))
            {
                Log.LogError("Bitget private stream refused {Op} with {Code}: {Message}", root.Str("op"), root.Str("code"), root.Str("msg"));
            }

            return;
        }

        string code = root.Str("code");
        if (code.Length == 0 || string.Equals(code, LoginOk, StringComparison.Ordinal))
        {
            Subscribe();
            return;
        }

        // Nothing can be traded from here on, and the socket stays open, so this has to be loud: a node whose private
        // stream never authenticated places orders it is never told the fate of.
        Log.LogError("Bitget private stream login failed with {Code}: {Message}", code, root.Str("msg"));
    }

    /// <summary>
    /// An order's life. The venue pushes the whole order on every change, with the increment of this change beside it -
    /// the trade id, the price and the size of the fill that caused it - so a status of partially filled or filled is
    /// both a state and a fill.
    /// <para>
    /// The trade id is what stops a fill being booked twice. The venue repeats an order's state on a reconnection and
    /// on a subscription, so without it a resubscribe would double every position.
    /// </para>
    /// </summary>
    private void HandleOrderUpdate(JsonElement o)
    {
        string clientOid = o.Str("clientOid");
        string venueId = o.Str("orderId");
        // Preserve exact ids (including a native id ending in "-R") before trying a known
        // replacement. An adopted order may be identified solely by the venue.
        Order? order = OrderPlacedHere(clientOid, venueId);
        if (!IsFutures && order is null && clientOid.EndsWith(ReplacementSuffix, StringComparison.Ordinal))
        {
            order = OrderPlacedHere(Engine(clientOid), venueId);
        }

        if (order is null || venueId.Length == 0)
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
        UnixNanos ts = o.Has("uTime") ? o.Ms("uTime") : o.Has("cTime") ? o.Ms("cTime") : Clock.Timestamp;
        string status = o.Str("status");

        if (!IsFutures && clientOid.Length != 0)
        {
            lock (_gate)
            {
                if (_replacing.TryGetValue(clientOrderId, out var pending))
                {
                    if (clientOid == pending.Previous && status is "canceled" or "cancelled")
                    {
                        pending.Cancellation = o.Clone();
                        return;
                    }

                    if (clientOid == pending.Next)
                    {
                        _spotIds[clientOrderId] = clientOid;
                        pending.Outcome.TrySetResult(
                            status is "filled" or "full_fill" or "cancelled" or "canceled" or "rejected"
                                ? ReplacementOutcome.ConfirmedClosed
                                : ReplacementOutcome.ConfirmedNewLeg);
                    }
                }

                if (_spotIds.TryGetValue(clientOrderId, out string? current) && current != clientOid && !IsFill(status))
                {
                    return;
                }
            }
        }

        if (order.Status == OrderStatus.PendingUpdate && (status is "live" or "new" || IsFill(status)))
        {
            decimal size = o.Dec("size");
            decimal limit = o.Dec("price");
            GenerateOrderUpdated(strategyId, marketKey, clientOrderId, venueOrderId,
                size > 0m ? instrument.MakeQuantity(size) : order.Quantity,
                limit > 0m ? instrument.MakePrice(limit) : order.Price, order.TriggerPrice, ts);
            if (!IsFill(status))
            {
                return;
            }
        }

        if (IsFill(status))
        {
            HandleFill(o, order, strategyId, instrument, clientOrderId, venueOrderId, o.Long("fillTime") > 0 ? o.Ms("fillTime") : ts);
            return;
        }

        if (order.IsClosed) { return; }
        switch (status)
        {
            case "live":
            case "new":
                if (!order.IsOpen && !order.IsClosed) { GenerateOrderAccepted(strategyId, marketKey, clientOrderId, venueOrderId, ts); }
                break;

            // The venue spells this with one L on one market and two on the other, so both are read rather than
            // whichever one happened to be tried first.
            case "cancelled":
            case "canceled":
                GenerateOrderCanceled(strategyId, marketKey, clientOrderId, venueOrderId, ts);
                break;
            case "rejected":
                GenerateOrderRejected(strategyId, marketKey, clientOrderId, o.Str("msg"), ts);
                break;
        }
    }

    private static bool IsFill(string status) =>
        string.Equals(status, "partially_filled", StringComparison.Ordinal)
        || string.Equals(status, "filled", StringComparison.Ordinal)
        || string.Equals(status, "partial_fill", StringComparison.Ordinal)
        || string.Equals(status, "full_fill", StringComparison.Ordinal);

    private void HandleFill(JsonElement o, Order? order, StrategyId strategyId, Instrument instrument, ClientOrderId clientOrderId, VenueOrderId venueOrderId, UnixNanos ts)
    {
        decimal size = o.Dec("baseVolume");
        decimal price = o.Dec("fillPrice");
        if (size <= 0m || price <= 0m)
        {
            // A state change with no increment on it - the venue closing an order that filled in an earlier push -
            // which is not a fill and must not be booked as one.
            return;
        }

        string tradeId = o.Str("tradeId");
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

        Quantity filled = instrument.MakeQuantity(size);
        Price at = instrument.MakePrice(price);
        string scope = o.Str("tradeScope");
        LiquiditySide liquidity = scope.Equals("M", StringComparison.OrdinalIgnoreCase) || scope.Equals("maker", StringComparison.OrdinalIgnoreCase)
            ? LiquiditySide.Maker
            : LiquiditySide.Taker;

        // The venue's own fee when it sends one, and the instrument's rate when it does not. A fill report read back
        // over REST carries the venue's figure and reconciliation replaces this with it.
        Currency feeCurrency = o.Str("fillFeeCoin") is { Length: > 0 } coin ? Currency.FromCode(coin) : instrument.QuoteCurrency;
        Money commission = o.Has("fillFee")
            ? new Money(Math.Abs(o.Dec("fillFee")), feeCurrency)
            : instrument.CalculateCommission(filled, at, liquidity);

        GenerateOrderFilled(
            strategyId,
            instrument.Id,
            clientOrderId,
            venueOrderId,
            null,
            new TradeId(tradeId.Length > 0 ? tradeId : Guid.NewGuid().ToString("N")),
            string.Equals(o.Str("side"), "buy", StringComparison.OrdinalIgnoreCase) ? OrderSide.Buy : OrderSide.Sell,
            order?.Type ?? MapOrderType(o.Str("orderType")),
            filled,
            at,
            instrument.QuoteCurrency,
            commission,
            liquidity,
            ts);
    }

    /// <summary>
    /// Balances. Spot names a currency <c>coin</c> and the derivatives name it <c>marginCoin</c>, and the derivative
    /// rows carry an equity that includes unrealised profit where a spot row carries only what is held.
    /// </summary>
    private void HandleBalances(JsonElement data, UnixNanos ts, bool snapshot)
    {
        if (data.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        List<AccountBalance> all;
        lock (_gate)
        {
            if (snapshot) { _balances.Clear(); }
            foreach (JsonElement row in data.EnumerateArray())
            {
                if (Balance(row) is { } balance)
                {
                    _balances[balance.Total.Currency] = balance;
                }
            }

            all = [.. _balances.Values];
        }

        if (all.Count > 0 || snapshot)
        {
            GenerateAccountState(all, [], reported: true, ts, defaultLeverage: _appliedLeverage);
        }
    }

    private static AccountBalance? Balance(JsonElement row)
    {
        string code = row.Str("coin") is { Length: > 0 } coin ? coin : row.Str("marginCoin");
        if (code.Length == 0)
        {
            return null;
        }

        Currency currency = Currency.FromCode(code);
        decimal available = row.Dec("available");

        // The derivative account reports equity, which already includes what is locked behind positions; the spot
        // account reports what is free and what is frozen and locked separately.
        decimal total = row.Has("accountEquity") ? row.Dec("accountEquity")
            : row.Has("equity") ? row.Dec("equity")
            : available + row.Dec("frozen") + row.Dec("locked");

        return AccountBalance.Of(new Money(total, currency), new Money(Math.Max(0m, total - available), currency));
    }

    private async Task PublishAccountStateAsync(CancellationToken ct)
    {
        try
        {
            JsonElement data = IsFutures
                ? await _http.GetSignedAsync(FuturesAccountsPath, _http.Query(), ct).ConfigureAwait(false)
                : await _http.GetSignedAsync(SpotAssetsPath, null, ct).ConfigureAwait(false);

            HandleBalances(data, Clock.Timestamp, snapshot: true);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.LogError(e, "Failed to load Bitget {Market} account state", Market);
        }
    }

    /// <summary>
    /// Sets the configured leverage at the venue, per contract, before anything is traded.
    /// <para>
    /// On this venue leverage is account state per contract and an order carries none, so a strategy written for 3x
    /// would otherwise be traded at whatever the account was last left on - and would backtest and paper at 3x while
    /// going live at something else, with nothing saying so.
    /// </para>
    /// <para>
    /// The venue takes leverage PER SIDE. The <c>holdSide</c> parameter names the long or the short book, and the two
    /// modes treat it differently: crossed margin holds one figure for a contract and takes no side, while isolated
    /// margin holds one per side. The engine's configuration carries ONE figure, so an isolated account is set to that
    /// figure on both sides - which means asymmetric leverage cannot be expressed here at all, and saying so is better
    /// than adding a second field nothing else in the engine has.
    /// </para>
    /// <para>
    /// A refusal is logged and does not stop the node: it is usually the venue saying the account is not entitled to
    /// the figure asked for, which a node cannot fix and a person needs to read.
    /// </para>
    /// </summary>

    /// <summary>
    /// The instruments a leverage applies to: the ids the configuration named, resolved against what was loaded, or
    /// everything loaded when it named none. Naming them is what keeps this to the contracts a run will trade.
    /// </summary>
    private IReadOnlyList<Instrument> Configured()
    {
        if (_config.InstrumentProvider.LoadIds.Count > 0)
        {
            return [.. _config.InstrumentProvider.LoadIds.Select(Find).OfType<Instrument>().DistinctBy(i => i.Id)];
        }

        return [.. _instruments.GetAll().Concat(Services.Cache.Instruments(Venue)).Where(BelongsHere).DistinctBy(i => i.Id)];
    }

    private async Task ApplyLeverageAsync(CancellationToken ct)
    {
        _appliedLeverage = null;
        if (_config.Leverage is not { } leverage || !IsFutures)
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
        string?[] sides = _config.MarginMode == BitgetMarginMode.Isolated ? [LongSide, ShortSide] : [null];
        if (configured.Count > BitgetVenue.RequestsPerWindow / sides.Length)
        {
            throw new InvalidOperationException(
                $"A leverage of {Json.Fmt(leverage)} is configured and this client loaded {configured.Count} instruments, "
                + $"requiring {configured.Count * sides.Length} calls, above the Bitget window ({BitgetVenue.RequestsPerWindow}): "
                + "setting it on all of them would be refused part-way through and leave positions sized two "
                + "different ways. Name the instruments to trade under instrumentProvider.loadIds.");
        }

        // Before anything is sent. A venue asked for more leverage than it grants does not refuse - it grants
        // what it will and trades on, so the strategy would run at a size it was never tested at.
        LeverageGuard.EnsureGranted(leverage, configured, BitgetVenue.Venue.Value);

        string value = Json.Fmt(leverage);
        bool applied = configured.Count > 0;

        foreach (Instrument instrument in configured)
        {
            // Nothing, one side, then the other: crossed margin takes no side and refuses one, isolated margin holds
            // a figure per side and has to be told both.
            foreach (string? side in sides)
            {
                Dictionary<string, object> body = new(StringComparer.Ordinal)
                {
                    ["symbol"] = instrument.RawSymbol!.Value,
                    ["productType"] = Market,
                    ["marginCoin"] = instrument.SettlementCurrency.Code,
                    ["leverage"] = value,
                };

                if (side is not null)
                {
                    body["holdSide"] = side;
                }

                try
                {
                    await _http.PostSignedAsync(BitgetVenue.LeveragePath, body, ct).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    applied = false;
                    Log.LogError(
                        e,
                        "Bitget refused {Leverage}x on {Instrument}{Side}; it will trade at whatever the account is set to",
                        leverage,
                        instrument.Id,
                        side is null ? string.Empty : " " + side);
                }
            }
        }

        if (applied) { _appliedLeverage = leverage; }
    }

    /// <summary>The venue's name for the long book, which an isolated-margin leverage is set on separately.</summary>
    private const string LongSide = "long";

    /// <summary>The venue's name for the short book.</summary>
    private const string ShortSide = "short";

    // ----- helpers -----

    private bool BelongsHere(Instrument instrument) => instrument.Id.Venue == Venue && (IsFutures
        ? instrument.InstrumentClass is InstrumentClass.Swap or InstrumentClass.Future
            && instrument.SettlementCurrency.Code == BitgetVenue.Quote(_config.ProductType, _config.TradingMode)
        : instrument.InstrumentClass == InstrumentClass.Spot);

    private Instrument? Find(MarketKey id) =>
        (_instruments.Find(id) ?? Services.Cache.Instrument(id)) is { } instrument && BelongsHere(instrument) ? instrument : null;

    private string Raw(MarketKey id) => _http.ToRawSymbol(id);

    /// <summary>What the venue calls the margin mode this client trades in.</summary>
    private string MarginMode => _config.MarginMode == BitgetMarginMode.Isolated ? "isolated" : "crossed";

    // ----- commands -----

    public override async Task SubmitOrderAsync(SubmitOrder command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        Order order = command.Order;
        Instrument? instrument = Find(order.MarketKey);
        if (instrument is null)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, $"instrument {order.MarketKey} unknown to the Bitget {Market} client", Clock.Timestamp);
            return;
        }

        if (order.DisplayQuantity is not null)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "The Bitget adapter cannot represent a display quantity.", Clock.Timestamp);
            return;
        }
        if (!IsFutures && order.IsReduceOnly)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "Bitget spot has no reduce-only order.", Clock.Timestamp);
            return;
        }


        if (order.IsPostOnly && order.TimeInForce is (TimeInForce.Ioc or TimeInForce.Fok))
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "A post-only Bitget order cannot use an immediate lifetime.", Clock.Timestamp);
            return;
        }

        if (order.Type is not (OrderType.Market or OrderType.Limit))
        {
            // The venue takes a trigger order through a separate family of endpoints - its plan orders - with their
            // own cancel, their own amend and their own stream channel. None of that could be checked against a real
            // account while this was written, and a stop that is placed and cannot be cancelled is worse than one
            // that was never accepted, so it is refused here and the caller is told which order types do work.
            GenerateOrderRejected(
                order.StrategyId,
                order.MarketKey,
                order.ClientOrderId,
                $"order type {order.Type} is not supported by the Bitget {Market} client; it sends market and limit orders",
                Clock.Timestamp);
            return;
        }

        if (order.IsQuoteQuantity && (IsFutures || order.Type != OrderType.Market || order.IsSell))
        {
            GenerateOrderRejected(
                order.StrategyId,
                order.MarketKey,
                order.ClientOrderId,
                $"a quote quantity is only accepted on a Bitget spot market buy, and this is a {Market} {order.Type} {(order.IsBuy ? "buy" : "sell")}",
                Clock.Timestamp);
            return;
        }

        if (!IsFutures && order.Type == OrderType.Market && order.IsBuy && !order.IsQuoteQuantity)
        {
            // The venue sizes a spot market BUY in the quote currency - the same shape Binance has - and offers no
            // field that would take a base amount instead. Converting one would need a price this client does not
            // have and would fill a different size than was asked for, so it is refused and named.
            GenerateOrderRejected(
                order.StrategyId,
                order.MarketKey,
                order.ClientOrderId,
                "Bitget sizes a spot market buy in the quote currency, so this order has to carry a quote quantity",
                Clock.Timestamp);
            return;
        }

        if (order.TimeInForce is not (TimeInForce.Gtc or TimeInForce.Ioc or TimeInForce.Fok))
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId,
                $"Time in force {order.TimeInForce} is not supported on Bitget.", Clock.Timestamp);
            return;
        }

        GenerateOrderSubmitted(order.StrategyId, order.MarketKey, order.ClientOrderId, Clock.Timestamp);
        try
        {
            await _http.PostSignedAsync(IsFutures ? FuturesPlaceOrderPath : SpotPlaceOrderPath, Body(order, instrument), ct).ConfigureAwait(false);
        }
        catch (BitgetApiException e)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, e.Msg.Length > 0 ? e.Msg : e.Message, Clock.Timestamp);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, e.Message, Clock.Timestamp);
        }
    }

    /// <summary>
    /// The body of an order. Four fields the derivative endpoint demands that spot has no concept of - the product
    /// type, the margin mode, the margin coin and reduce-only - and one field that means different things on the two:
    /// <c>size</c> is a base amount everywhere except a spot market buy, where the venue takes the quote amount.
    /// </summary>
    private Dictionary<string, object> Body(Order order, Instrument instrument)
    {
        Dictionary<string, object> body = new(StringComparer.Ordinal)
        {
            ["symbol"] = instrument.RawSymbol!.Value,
            ["side"] = order.IsBuy ? "buy" : "sell",
            ["orderType"] = order.Type == OrderType.Limit ? "limit" : "market",
            ["size"] = Json.Fmt(order.Quantity.Value),
            ["clientOid"] = order.ClientOrderId.Value,

            // The venue's word for time in force. A market order is filled or gone, so the only one that changes
            // anything is on a limit order - but the field is required on both.
            ["force"] = Force(order),
        };

        if (order.Type == OrderType.Limit)
        {
            body["price"] = Json.Fmt(order.Price!.Value.Value);
        }

        if (!IsFutures)
        {
            return body;
        }

        body["productType"] = Market;
        body["marginMode"] = MarginMode;
        body["marginCoin"] = instrument.SettlementCurrency.Code;
        if (order.IsReduceOnly)
        {
            body["reduceOnly"] = "YES";
        }

        return body;
    }

    /// <summary>
    /// What the venue calls a time in force. Post-only is one of the values rather than a flag beside them, so an
    /// order that is both post-only and immediate-or-cancel cannot be expressed - and immediate wins, because that is
    /// the instruction that changes whether the order rests at all.
    /// </summary>
    private static string Force(Order order) => order.TimeInForce switch
    {
        TimeInForce.Ioc => "ioc",
        TimeInForce.Fok => "fok",
        _ => order.IsPostOnly ? "post_only" : "gtc",
    };

    /// <summary>
    /// Changes an order that is already placed.
    /// <para>
    /// The two markets do this differently and both are honoured. The derivative endpoint amends in place, keeping the
    /// order and its queue position. Spot has no amend and a cancel-and-replace instead, which is the venue's own
    /// endpoint rather than two requests from here: it takes the order to cancel and the replacement together, so
    /// there is no window in which neither exists.
    /// </para>
    /// <para>
    /// Spot's replacement is a NEW order at the venue and needs a new client order id, which the venue insists on. The
    /// engine's id is reused with a marker appended, so the order the venue then reports is still the engine's order.
    /// </para>
    /// </summary>
    public override async Task ModifyOrderAsync(ModifyOrder command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        Instrument? instrument = Find(command.MarketKey);
        if (instrument is null)
        {
            GenerateOrderModifyRejected(
                command.StrategyId,
                command.MarketKey,
                command.ClientOrderId,
                command.VenueOrderId,
                $"instrument {command.MarketKey} unknown to the Bitget {Market} client",
                Clock.Timestamp);
            return;
        }

        ct.ThrowIfCancellationRequested();
        if (IsFutures && (command.TriggerPrice is not null || (command.Quantity is null && command.Price is null)))
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                "The Bitget futures endpoint requires a new price or size and cannot amend triggers.", Clock.Timestamp);
            return;
        }

        Dictionary<string, object> body = new(StringComparer.Ordinal)
        {
            ["symbol"] = instrument.RawSymbol!.Value,
        };

        Replacement? replacement = null;
        if (IsFutures)
        {
            AddOrderReference(body, command.ClientOrderId, command.VenueOrderId);
            body["productType"] = Market;
            body["marginCoin"] = instrument.SettlementCurrency.Code;
            body["newClientOid"] = command.ClientOrderId.Value;
            if (command.Quantity is { } size)
            {
                body["newSize"] = Json.Fmt(size.Value);
            }

            if (command.Price is { } price)
            {
                body["newPrice"] = Json.Fmt(price.Value);
            }
        }
        else
        {
            Order? cached = Services.Cache.Order(command.ClientOrderId);
            if ((command.Quantity ?? cached?.Quantity) is not { } quantity || (command.Price ?? cached?.Price) is not { } price)
            {
                GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                    "A spot replacement requires a quantity and a limit price.", Clock.Timestamp);
                return;
            }

            lock (_gate)
            {
                string previous = ActiveId(command.ClientOrderId);
                AddOrderReference(body, command.ClientOrderId, command.VenueOrderId);
                replacement = new Replacement(previous, previous + ReplacementSuffix);
                if (!_replacing.TryAdd(command.ClientOrderId, replacement)) { replacement = null; }
            }

            if (replacement is null)
            {
                GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                    "The previous spot replacement is still pending.", Clock.Timestamp);
                return;
            }

            body["newClientOid"] = replacement.Next;
            body["size"] = Json.Fmt(quantity.Value);
            body["price"] = Json.Fmt(price.Value);
        }

        GenerateOrderPendingUpdate(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, Clock.Timestamp);
        bool confirmedRefusal = false;
        try
        {
            var response = await _http.PostSignedAsync(IsFutures ? FuturesModifyOrderPath : SpotCancelReplacePath, body, ct).ConfigureAwait(false);
            if (replacement is not null)
            {
                if (response.ValueKind == JsonValueKind.Object && response.TryGetProperty("success", out var result)
                    && result.ValueKind != JsonValueKind.True && !string.Equals(response.Str("success"), "success", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(response.Str("success"), "true", StringComparison.OrdinalIgnoreCase))
                {
                    confirmedRefusal = true;
                    throw new InvalidDataException("Bitget declined the replacement. " + response.Str("msg"));
                }
                lock (_gate)
                {
                    _spotIds[command.ClientOrderId] = replacement.Next;
                }
            }
        }
        catch (BitgetApiException e)
        {
            confirmedRefusal = true;
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, e.Msg.Length > 0 ? e.Msg : e.Message, Clock.Timestamp);
        }
        catch (OperationCanceledException)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                "Amendment unconfirmed. Reconcile with Bitget before retrying.", Clock.Timestamp);
            if (ct.IsCancellationRequested) { throw; }
        }
        catch (Exception e)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, e.Message, Clock.Timestamp);
        }
        finally
        {
            if (replacement is not null)
            {
                JsonElement? canceled = null;
                lock (_gate)
                {
                    _replacing.Remove(command.ClientOrderId);
                    if (ActiveId(command.ClientOrderId) == replacement.Next)
                    {
                        replacement.Outcome.TrySetResult(ReplacementOutcome.ConfirmedNewLeg);
                    }
                    else if (confirmedRefusal)
                    {
                        canceled = replacement.Cancellation;
                        replacement.Outcome.TrySetResult(canceled is not null
                            ? ReplacementOutcome.ConfirmedClosed
                            : ReplacementOutcome.ConfirmedRefused);
                    }
                    else
                    {
                        // A lost reply cannot treat a buffered old-leg cancel as terminal because
                        // the replacement leg may already be live on the venue.
                        replacement.Outcome.TrySetResult(ReplacementOutcome.Unresolved);
                    }
                }

                if (canceled is { } previous)
                {
                    HandleOrderUpdate(previous);
                }
            }
        }
    }

    private void AddOrderReference(Dictionary<string, object> body, ClientOrderId clientId, VenueOrderId? venueId)
    {
        string active = ActiveId(clientId);
        // A confirmed spot replacement has a new client ID before its new venue ID arrives on the stream.
        if (active != clientId.Value || venueId is null) { body["clientOid"] = active; }
        else { body["orderId"] = venueId.Value.Value; }
    }

    private string ActiveId(ClientOrderId id)
    {
        lock (_gate)
        {
            return _spotIds.GetValueOrDefault(id, id.Value);
        }
    }

    /// <summary>
    /// What is appended to a client order id when a spot order is replaced, because the venue refuses a replacement
    /// that reuses the id being cancelled. It is read back off an id so that the engine's order is still found.
    /// </summary>
    public const string ReplacementSuffix = "-R";

    public override Task CancelAllOrdersAsync(CancelAllOrders command, CancellationToken ct)
        => base.CancelAllOrdersAsync(command, ct);

    private async Task<OrderStatusReport?> QuerySpotOrderByClientOidAsync(MarketKey marketKey, string clientOid, CancellationToken ct)
    {
        try
        {
            JsonElement data = await _http
                .GetSignedAsync(SpotOrderInfoPath, _http.Query(("symbol", Raw(marketKey)), ("clientOid", clientOid)), ct)
                .ConfigureAwait(false);
            foreach (JsonElement o in Items(data))
            {
                if (ParseOrder(o) is { } report)
                {
                    return report;
                }
            }
        }
        catch (BitgetApiException e) when (BitgetVenue.ErrorsThatMeanNoSuchInstrument.Contains(e.Code))
        {
            return null;
        }

        return null;
    }

    public override async Task CancelOrderAsync(CancelOrder command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!IsFutures)
        {
            // The order that survives depends on the replacement outcome. Either the new leg's
            // stream message or the HTTP reply can establish it. Never wait under the mapping lock.
            Task<ReplacementOutcome>? pending;
            string? candidateNext = null;
            lock (_gate)
            {
                if (_replacing.TryGetValue(command.ClientOrderId, out var activeReplacement))
                {
                    pending = activeReplacement.Outcome.Task;
                    candidateNext = activeReplacement.Next;
                }
                else
                {
                    pending = null;
                }
            }

            if (pending is not null)
            {
                ReplacementOutcome outcome = await pending.WaitAsync(ct).ConfigureAwait(false);
                if (outcome == ReplacementOutcome.ConfirmedClosed
                    || Services.Cache.Order(command.ClientOrderId)?.IsClosed == true)
                {
                    return;
                }

                if (outcome == ReplacementOutcome.Unresolved)
                {
                    try
                    {
                        OrderStatusReport? nextReport = await QuerySpotOrderByClientOidAsync(command.MarketKey, candidateNext!, ct).ConfigureAwait(false);
                        if (nextReport is not null)
                        {
                            lock (_gate) { _spotIds[command.ClientOrderId] = candidateNext!; }
                            if (!nextReport.IsOpen) { return; }
                        }
                        else
                        {
                            OrderStatusReport? priorReport = await GenerateOrderStatusReportAsync(command.MarketKey, command.ClientOrderId, command.VenueOrderId, ct).ConfigureAwait(false);
                            if (priorReport is not null && !priorReport.IsOpen) { return; }
                            if (priorReport is null)
                            {
                                GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                                    "Replacement outcome unconfirmed. Reconcile with Bitget before retrying.", Clock.Timestamp);
                                return;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                    catch (Exception e)
                    {
                        GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                            $"Replacement outcome unconfirmed ({e.Message}). Reconcile with Bitget before retrying.", Clock.Timestamp);
                        return;
                    }
                }
            }
        }

        Dictionary<string, object> body = new(StringComparer.Ordinal)
        {
            ["symbol"] = Raw(command.MarketKey),
        };
        AddOrderReference(body, command.ClientOrderId, command.VenueOrderId);

        if (IsFutures)
        {
            body["productType"] = Market;
            if (Find(command.MarketKey) is { } instrument)
            {
                body["marginCoin"] = instrument.SettlementCurrency.Code;
            }
        }

        ct.ThrowIfCancellationRequested();
        GenerateOrderPendingCancel(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, Clock.Timestamp);
        try
        {
            await _http.PostSignedAsync(IsFutures ? FuturesCancelOrderPath : SpotCancelOrderPath, body, ct).ConfigureAwait(false);
        }
        catch (BitgetApiException e)
        {
            GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, e.Msg.Length > 0 ? e.Msg : e.Message, Clock.Timestamp);
        }
        catch (OperationCanceledException)
        {
            GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                "Cancel unconfirmed. Reconcile with Bitget before retrying.", Clock.Timestamp);
            if (ct.IsCancellationRequested) { throw; }
        }
        catch (Exception e)
        {
            GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId, e.Message, Clock.Timestamp);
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
        if (clientOrderId is null && venueOrderId is null) { return null; }
        List<(string Name, string Value)> parameters = [("symbol", Raw(marketKey))];
        if (clientOrderId is { } c)
        {
            parameters.Add(("clientOid", ActiveId(c)));
        }
        else if (venueOrderId is { } v)
        {
            parameters.Add(("orderId", v.Value));
        }

        try
        {
            JsonElement data = await _http
                .GetSignedAsync(IsFutures ? FuturesOrderDetailPath : SpotOrderInfoPath, _http.Query([.. parameters]), ct)
                .ConfigureAwait(false);

            foreach (JsonElement o in Items(data))
            {
                if (ParseOrder(o) is { } report)
                {
                    return report;
                }
            }
        }
        catch (BitgetApiException e) when (BitgetVenue.ErrorsThatMeanNoSuchInstrument.Contains(e.Code))
        {
            return null;
        }

        return null;
    }

    public override async Task<IReadOnlyList<OrderStatusReport>> GenerateOrderStatusReportsAsync(MarketKey? marketKey, UnixNanos? start, UnixNanos? end, bool openOnly, CancellationToken ct)
    {
        List<(string Name, string Value)> parameters = [("limit", ReportPage.ToString(CultureInfo.InvariantCulture))];
        if (marketKey is { } id)
        {
            parameters.Add(("symbol", Raw(id)));
        }

        if (!openOnly && start is { } s)
        {
            parameters.Add(("startTime", s.ToMilliseconds().ToString(CultureInfo.InvariantCulture)));
        }

        if (!openOnly && end is { } e)
        {
            parameters.Add(("endTime", e.ToMilliseconds().ToString(CultureInfo.InvariantCulture)));
        }

        string path = (IsFutures, openOnly) switch
        {
            (true, true) => FuturesOpenOrdersPath,
            (true, false) => FuturesOrderHistoryPath,
            (false, true) => SpotOpenOrdersPath,
            (false, false) => SpotOrderHistoryPath,
        };

        List<OrderStatusReport> reports = [];
        await foreach (JsonElement o in ReportRows(path, parameters, "orderId", ct).ConfigureAwait(false))
        {
            if (ParseOrder(o, openOnly) is { } report && (openOnly || !(report.TsLast < start || report.TsLast > end)))
            {
                reports.Add(report);
            }
        }

        if (!openOnly)
        {
            var known = reports.Select(r => r.VenueOrderId).ToHashSet();
            var active = await GenerateOrderStatusReportsAsync(marketKey, null, null, true, ct).ConfigureAwait(false);
            reports.AddRange(active.Where(r => r.IsOpen && !(r.TsLast < start || r.TsLast > end)
                && known.Add(r.VenueOrderId)));
        }

        return reports;
    }

    public override async Task<IReadOnlyList<FillReport>> GenerateFillReportsAsync(MarketKey? marketKey, VenueOrderId? venueOrderId, UnixNanos? start, UnixNanos? end, CancellationToken ct)
    {
        List<(string Name, string Value)> parameters = [("limit", ReportPage.ToString(CultureInfo.InvariantCulture))];
        if (marketKey is { } id)
        {
            parameters.Add(("symbol", Raw(id)));
        }

        if (venueOrderId is { } v)
        {
            parameters.Add(("orderId", v.Value));
        }

        if (start is { } s)
        {
            parameters.Add(("startTime", s.ToMilliseconds().ToString(CultureInfo.InvariantCulture)));
        }

        if (end is { } e)
        {
            parameters.Add(("endTime", e.ToMilliseconds().ToString(CultureInfo.InvariantCulture)));
        }

        string path = IsFutures ? FuturesFillsPath : SpotFillsPath;
        List<FillReport> fills = [];
        HashSet<(MarketKey, string, string)> seen = [];
        await foreach (JsonElement x in ReportRows(path, parameters, "tradeId", ct).ConfigureAwait(false))
        {
            Instrument? instrument = Find(_http.ToMarketKey(x.Str("symbol")));
            if (instrument is null)
            {
                continue;
            }

            var time = x.Ms("cTime");
            if (time < start || time > end) { continue; }

            // Spot reports a fill's price as an average and its size in base currency; the derivatives name the two
            // fields differently and mean the same thing.
            decimal price = x.Has("priceAvg") ? x.Dec("priceAvg") : x.Dec("price");
            decimal size = x.Has("baseVolume") ? x.Dec("baseVolume") : x.Dec("size");
            if (size <= 0m || price <= 0m || !seen.Add((instrument.Id, x.Str("orderId"), x.Str("tradeId")))) { continue; }
            (decimal fee, Currency feeCurrency) = Fee(x, instrument);

            fills.Add(new FillReport(
                AccountId,
                instrument.Id,
                new VenueOrderId(x.Str("orderId")),
                new TradeId(x.Str("tradeId")),
                string.Equals(x.Str("side"), "buy", StringComparison.OrdinalIgnoreCase) ? OrderSide.Buy : OrderSide.Sell,
                instrument.MakeQuantity(size),
                instrument.MakePrice(price),
                new Money(fee, feeCurrency),
                x.Str("tradeScope") == "M" || string.Equals(x.Str("tradeScope"), "maker", StringComparison.OrdinalIgnoreCase)
                    ? LiquiditySide.Maker : LiquiditySide.Taker,
                time,
                Clock.Timestamp,
                Guid.NewGuid(),
                null));
        }

        return fills;
    }

    /// <summary>
    /// What a fill cost. The venue puts it in a <c>feeDetail</c> that is an OBJECT on spot and an ARRAY on the
    /// derivatives, and reports it as a negative number - a fee is something taken away - so it is read from either
    /// shape and turned positive, because a commission is a cost everywhere above the adapter.
    /// </summary>
    private static (decimal Fee, Currency Currency) Fee(JsonElement x, Instrument instrument)
    {
        if (!x.Has("feeDetail"))
        {
            return (0m, instrument.QuoteCurrency);
        }

        JsonElement detail = x.GetProperty("feeDetail");
        JsonElement row = detail.ValueKind == JsonValueKind.Array
            ? detail.GetArrayLength() > 0 ? detail[0] : default
            : detail;

        if (row.ValueKind != JsonValueKind.Object)
        {
            return (0m, instrument.QuoteCurrency);
        }

        decimal fee = row.Has("totalFee") ? row.Dec("totalFee") : row.Dec("fee");
        string code = row.Str("feeCoin");
        return (Math.Abs(fee), code.Length > 0 ? Currency.FromCode(code) : instrument.QuoteCurrency);
    }

    /// <summary>
    /// What the account holds, which a spot account never has. The venue reports a position's side as a word and its
    /// size as a positive number, so nothing has to read a sign.
    /// </summary>
    public override async Task<IReadOnlyList<PositionStatusReport>> GeneratePositionStatusReportsAsync(MarketKey? marketKey, UnixNanos? start, UnixNanos? end, CancellationToken ct)
    {
        if (!IsFutures)
        {
            return [];
        }

        JsonElement data = await _http.GetSignedAsync(FuturesPositionsPath, _http.Query(), ct).ConfigureAwait(false);
        List<PositionStatusReport> reports = [];
        foreach (JsonElement p in Items(data))
        {
            Instrument? instrument = Find(_http.ToMarketKey(p.Str("symbol")));
            if (instrument is null || (marketKey is { } wanted && instrument.Id != wanted))
            {
                continue;
            }

            decimal total = p.Dec("total");
            bool isLong = string.Equals(p.Str("holdSide"), LongSide, StringComparison.OrdinalIgnoreCase);
            decimal average = p.Dec("openPriceAvg");

            reports.Add(new PositionStatusReport(
                AccountId,
                instrument.Id,

                // Flat is still a position the venue lists, and reporting it keeps reconciliation able to close one
                // this node thinks is open.
                total == 0m ? PositionSide.Flat : isLong ? PositionSide.Long : PositionSide.Short,
                instrument.MakeQuantity(Math.Abs(total)),
                p.Has("uTime") ? p.Ms("uTime") : Clock.Timestamp,
                Clock.Timestamp,
                Guid.NewGuid(),
                null,
                average > 0m ? average : null));
        }

        return reports;
    }

    /// <summary>
    /// How many rows a report asks the venue for. The venue's own maximum for the order and fill endpoints, which is
    /// the same on both markets.
    /// </summary>
    private const int ReportPage = 100;

    private async IAsyncEnumerable<JsonElement> ReportRows(
        string path, List<(string Name, string Value)> parameters, string idField,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var query = _http.Query([.. parameters]);
        HashSet<string> cursors = new(StringComparer.Ordinal);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            JsonElement data = await _http.GetSignedAsync(path, query, ct).ConfigureAwait(false);
            int count = 0;
            string cursor = string.Empty;
            foreach (JsonElement row in Items(data))
            {
                count++;
                cursor = row.Str(idField);
                yield return row;
            }

            if (count < ReportPage)
            {
                yield break;
            }

            if (data.ValueKind == JsonValueKind.Object && data.Str("endId") is { Length: > 0 } endId)
            {
                cursor = endId;
            }

            if (cursor.Length == 0 || !cursors.Add(cursor))
            {
                throw new InvalidOperationException("Bitget returned a full report page without an advancing cursor.");
            }

            query["idLessThan"] = cursor;
        }
    }

    /// <summary>
    /// The rows of an answer. Spot answers these endpoints with a bare array and the derivatives wrap theirs in an
    /// object with the list under a name of its own and a cursor beside it - two names, one for orders and one for
    /// fills - so all three shapes are unwrapped here rather than at each call.
    /// </summary>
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

        if (data.ValueKind != JsonValueKind.Object)
        {
            yield break;
        }

        foreach (string name in new[] { "entrustedList", "fillList" })
        {
            if (data.TryGetProperty(name, out JsonElement list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in list.EnumerateArray())
                {
                    yield return item;
                }

                yield break;
            }
        }

        // A single order, which is what the detail endpoints answer with.
        if (data.Has("orderId"))
        {
            yield return data;
        }
    }

    private OrderStatusReport? ParseOrder(JsonElement o, bool openOnly = false)
    {
        Instrument? instrument = Find(_http.ToMarketKey(o.Str("symbol")));
        if (instrument is null || string.IsNullOrWhiteSpace(o.Str("orderId")))
        {
            return null;
        }

        string clientOid = o.Str("clientOid");
        bool spotOpen = !IsFutures && openOnly && !o.Has("price");
        decimal price = o.Dec(spotOpen ? "priceAvg" : "price");
        decimal average = o.Dec(spotOpen ? "basePrice" : "priceAvg");
        decimal size = o.Dec("size");
        decimal filled = o.Has("baseVolume") ? o.Dec("baseVolume") : o.Dec("accBaseVolume");
        OrderStatus status = MapStatus(o.Str("status") is { Length: > 0 } reported ? reported : o.Str("state"));
        if (!IsFutures && status == OrderStatus.Filled && filled > 0m
            && MapOrderType(o.Str("orderType")) == OrderType.Market && o.Str("side").Equals("buy", StringComparison.OrdinalIgnoreCase))
        {
            // The spot market buy request was denominated in quote. A full fill establishes its actual base size.
            size = filled;
        }

        if (size <= 0m) { return null; }
        UnixNanos created = o.Has("cTime") ? o.Ms("cTime") : Clock.Timestamp;
        UnixNanos updated = o.Has("uTime") ? o.Ms("uTime") : created;
        string force = o.Str("force");

        return new OrderStatusReport(
            AccountId,
            instrument.Id,

            // A spot order that was replaced carries the marker this client appended, and the engine's order is the
            // one without it.
            clientOid.Length == 0 ? null : new ClientOrderId(Engine(clientOid)),
            new VenueOrderId(o.Str("orderId")),
            string.Equals(o.Str("side"), "buy", StringComparison.OrdinalIgnoreCase) ? OrderSide.Buy : OrderSide.Sell,
            MapOrderType(o.Str("orderType")),
            MapTimeInForce(force),
            status,
            instrument.MakeQuantity(size),
            instrument.MakeQuantity(filled),
            created,
            updated,
            Clock.Timestamp,
            Guid.NewGuid(),
            price > 0m ? instrument.MakePrice(price) : null,
            null,
            TriggerType.Default,
            null,
            TrailingOffsetType.Price,
            null,
            average > 0m ? average : null,
            string.Equals(force, "post_only", StringComparison.OrdinalIgnoreCase),
            string.Equals(o.Str("reduceOnly"), "YES", StringComparison.OrdinalIgnoreCase),
            null,
            null,
            ContingencyType.None,
            null);
    }

    /// <summary>The engine's own client order id behind one this client gave the venue for a replacement.</summary>
    private string Engine(string clientOid)
    {
        while (!IsFutures && clientOid.Length > ReplacementSuffix.Length
            && clientOid.EndsWith(ReplacementSuffix, StringComparison.Ordinal)
            && Services.Cache.Order(new ClientOrderId(clientOid)) is null)
        {
            clientOid = clientOid[..^ReplacementSuffix.Length];
        }

        return clientOid;
    }

    private static OrderType MapOrderType(string orderType) =>
        string.Equals(orderType, "limit", StringComparison.OrdinalIgnoreCase) ? OrderType.Limit : OrderType.Market;

    private static TimeInForce MapTimeInForce(string force) => force.ToUpperInvariant() switch
    {
        "IOC" => TimeInForce.Ioc,
        "FOK" => TimeInForce.Fok,
        _ => TimeInForce.Gtc,
    };

    private static OrderStatus MapStatus(string status) => status switch
    {
        "live" or "new" or "init" => OrderStatus.Accepted,
        "partially_filled" or "partial_fill" => OrderStatus.PartiallyFilled,
        "filled" or "full_fill" => OrderStatus.Filled,
        "cancelled" or "canceled" => OrderStatus.Canceled,
        "rejected" => OrderStatus.Rejected,
        _ => OrderStatus.Accepted,
    };
}

public sealed class BitgetExecutionClientFactory : IExecutionClientFactory
{
    public string Name => "BITGET";

    public Type ConfigType => typeof(BitgetExecutionClientConfig);

    public IExecutionClient Create(ClientId clientId, ExecutionClientConfig config, TradingRuntimeServices services) =>
        new BitgetExecutionClient(clientId, (BitgetExecutionClientConfig)config, services);
}

public sealed class BitgetPlugin : Core.Plugins.IPlugin, Core.Adapters.IVenuePlugin
{
    public string Id => "bytex.bitget";

    /// <summary>
    /// Bitget as three families behind one host and one socket. Nothing about the address changes with the family and
    /// nothing about the path does either on the socket: what selects a family is the instrument type a subscription
    /// names and the product type a REST request carries, which is why the families here differ in their symbols,
    /// their fees, their funding and their configuration rather than in where to ask.
    /// <para>
    /// The venue's fourth product type, its coin-margined futures, is not a family. Its contract list answers with an
    /// empty array - measured - so there is nothing in it to declare, and declaring a family a host could offer and
    /// find empty would be worse than not declaring it.
    /// </para>
    /// <para>
    /// The two perpetual families both hold swaps, which is the one thing about this declaration that a reader should
    /// not take for granted: <c>FamilyFor</c> answers "which family handles a swap here" with the first of them, and
    /// the USDT family is written first because it holds 805 contracts to the USDC family's 49. Which of them an
    /// instrument really belongs to is decided by asking, not by that order.
    /// </para>
    /// </summary>
    public Core.Adapters.VenueDescriptor Describe() => new()
    {
        Venue = BitgetVenue.Venue,
        DisplayName = "Bitget",

        // A header on the request - the channel API code its broker programme issues - so an id changes nothing about
        // the order itself and rides outside the signature.
        BrokerTag = Core.Adapters.BrokerTag.RequestHeader,
        BrokerProgramme = Core.Adapters.BrokerProgramme.Carried,
        Families =
        [
            new Core.Adapters.VenueFamily
            {
                Name = "spot",
                InstrumentClasses = [InstrumentClass.Spot],
                PaysFunding = false,
                Collateral = VenueCollateral.None,
                HttpBase = BitgetVenue.DefaultHttpBase,
                WsBase = BitgetVenue.DefaultWsBase,
                Key = BitgetKey,
                Config = new Dictionary<string, string> { ["productType"] = nameof(BitgetProductType.Spot) },
                IgnoredConfig = ["accountType"],

                // What 3115 of the venue's 3169 pairs charge; the other 54 charge twice that, and every pair's own
                // rate is published on the instrument.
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

                    // Through the venue's own cancel-and-replace, which takes the cancellation and the replacement
                    // together rather than leaving a window in which neither order exists.
                    AmendOrders = true,
                },
            },
            new Core.Adapters.VenueFamily
            {
                Name = "usdt-futures",
                InstrumentClasses = [InstrumentClass.Swap],
                PaysFunding = true,
                Collateral = VenueCollateral.In(Currencies.USDT),
                HttpBase = BitgetVenue.DefaultHttpBase,
                WsBase = BitgetVenue.DefaultWsBase,
                Key = BitgetKey,
                Config = new Dictionary<string, string> { ["productType"] = nameof(BitgetProductType.UsdtFutures) },
                IgnoredConfig = ["accountType"],

                // Every one of the 805 contracts in this family charges these, and so does every one of the 49 in the
                // family below.
                DefaultFees = new Core.Adapters.VenueFees(0.0002m, 0.0006m),
                Capabilities = new Core.Adapters.VenueCapabilities
                {
                    LoadOneInstrument = true,
                    ListInstruments = true,
                    BarHistory = true,
                    FundingHistory = true,
                    MarketData = true,
                    Execution = true,

                    // A true amend here, keeping the order and its place in the queue.
                    AmendOrders = true,
                },
            },
            new Core.Adapters.VenueFamily
            {
                Name = "usdc-futures",
                InstrumentClasses = [InstrumentClass.Swap],
                PaysFunding = true,
                Collateral = VenueCollateral.In(Currencies.USDC),
                HttpBase = BitgetVenue.DefaultHttpBase,
                WsBase = BitgetVenue.DefaultWsBase,
                Key = BitgetKey,
                Config = new Dictionary<string, string> { ["productType"] = nameof(BitgetProductType.UsdcFutures) },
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
                    AmendOrders = true,
                },
            },
        ],
    };

    /// <summary>
    /// The same three parts on every family: one key, and a passphrase chosen when it was made that cannot be
    /// recovered afterwards. A host that offered two fields would leave a user with a key that looks complete and
    /// cannot sign anything.
    /// </summary>
    private static Core.Adapters.VenueKey BitgetKey => new()
    {
        Parts =
        [
            new Core.Adapters.VenueKeyPart("API key", BitgetVenue.EnvApiKey, Secret: false),
            new Core.Adapters.VenueKeyPart("API secret", BitgetVenue.EnvApiSecret, Secret: true),
            new Core.Adapters.VenueKeyPart("passphrase", BitgetVenue.EnvApiPassphrase, Secret: true),
        ],
    };

    public string Version => typeof(BitgetPlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(Core.Plugins.IPluginRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.AddDataClientFactory(new BitgetDataClientFactory());
        registry.AddExecutionClientFactory(new BitgetExecutionClientFactory());
    }
}
