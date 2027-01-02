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

namespace Bytex.Adapters.Binance;

/// <summary>
/// Order routing and execution reporting for a Binance spot, USDⓈ-margined futures or coin-margined futures account.
/// </summary>
public sealed partial class BinanceExecutionClient : ExecutionClientBase
{
    private readonly BinanceExecutionClientConfig _config;
    private readonly string _brokerPrefix;
    private readonly BinanceHttp _http;
    private readonly BinanceInstrumentProvider _instruments;
    private readonly bool _futures;
    private readonly object _accountGate = new();
    private readonly Dictionary<Currency, decimal> _held = [];
    private readonly object _replaceGate = new();
    private sealed class StreamHistory
    {
        public HashSet<(VenueOrderId Leg, TradeId Trade)> Trades { get; } = [];
        public VenueOrderId? Parent { get; set; }
        public VenueOrderId? Child { get; set; }
        public Dictionary<VenueOrderId, decimal> EffectiveSize { get; } = [];
        public HashSet<VenueOrderId> Terminals { get; } = [];
        public Dictionary<VenueOrderId, UnixNanos?> Replacing { get; } = [];
        public Dictionary<VenueOrderId, (decimal Filled, decimal? Average)> Previous { get; } = [];
    }
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Order, StreamHistory> _history = new();
    private readonly object _rotationGate = new();
    private CancellationTokenSource? _rotationLifetime;
    private Task? _rotation;
    private WebSocketClient? _userStream;
    private string? _listenKey;
    private Task? _keepAlive;
    private long _spotRequest;
    private long? _spotSubscription;
    private TaskCompletionSource<bool>? _spotReady;
    private CancellationTokenSource? _cts;

    public BinanceExecutionClient(ClientId clientId, BinanceExecutionClientConfig config, TradingRuntimeServices services)
        : base(clientId, BinanceVenue.Venue, new AccountId($"{BinanceVenue.Venue}-{config.AccountType.ToString().ToUpperInvariant()}"),
            config.AccountType == BinanceAccountType.Spot ? AccountType.Cash : AccountType.Margin, null, OmsType.Netting, services)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _futures = BinanceVenue.IsFutures(config.AccountType);
        _http = new BinanceHttp(config, Log, requireCredentials: true, config.RecvWindowMs);
        _instruments = new BinanceInstrumentProvider(_http, config.AccountType, config.InstrumentProvider, Log);
        _brokerPrefix = config.BrokerId is { Length: > 0 } broker ? broker : string.Empty;

        // This venue's leverage is a whole number, so a fraction cannot be honoured here. Refused when the client is
        // built rather than rounded: rounding picks a direction on somebody's behalf and changes the size of every
        // position, which is invisible in a result. Distinct from the venue REFUSING a whole number it is not
        // entitled to, which is logged and left to the venue's own words, because only the venue knows that.
        //
        // Both futures families, on the same documented grounds and with the limit written down: this venue checks
        // the API key before it looks at a parameter, so an unauthenticated call cannot be made to reject a
        // fraction and prove it. What decides the tie is direction - a refusal is a sentence somebody reads, and a
        // silently rounded leverage is a position a fifth smaller than the one that was tested.
        if (BinanceVenue.LeverageIsWholeNumber && _futures && config.Leverage is { } wanted && wanted != decimal.Truncate(wanted))
        {
            throw new ArgumentOutOfRangeException(
                nameof(config),
                wanted,
                string.Create(CultureInfo.InvariantCulture, $"Binance takes a whole-number leverage, so {wanted} cannot be set. Configure a whole number, or run ")
                + "this strategy on a venue that accepts fractions.");
        }
    }

    private string OrderPath => _http.Prefix + "/order";

    /// <summary>
    /// Every instrument this client may trade: what the node holds for this venue, plus anything its own provider
    /// loaded. Either can be empty on its own - a node may be handed its instruments directly, or may let the
    /// provider fetch them - so both are read.
    /// </summary>
    private IReadOnlyList<Instrument> Tradable() =>
        [.. Services.Cache.Instruments(Venue).Concat(_instruments.GetAll())
            .Where(i => i is CryptoPerpetual or CryptoFuture && i.IsInverse == (_config.AccountType == BinanceAccountType.CoinMFutures))
            .DistinctBy(i => i.Id)];

    /// <summary>
    /// Sets the configured leverage at the venue, per symbol, before anything is traded.
    /// <para>
    /// On this venue leverage is account state and an order carrying one is ignored, so a strategy written for 3x
    /// would otherwise be traded at whatever the account was last left on - and would backtest and paper at 3x while
    /// going live at something else, with nothing saying so. That disagreement between a test and a live run is the
    /// failure this exists to stop.
    /// </para>
    /// <para>
    /// Only for the futures families: a spot account has no leverage to set. Each of them sets it under its own
    /// prefix - the coin-margined endpoint was confirmed to exist by a POST to it being refused for the key rather
    /// than for the route - and the guard below runs before either is asked. A venue refusal is logged and does not
    /// stop the node, because it is usually the venue saying the account is not entitled to the figure asked for -
    /// which the node cannot fix and which a person needs to read rather than have a start silently abandoned.
    /// </para>
    /// </summary>
    private async Task ApplyLeverageAsync(CancellationToken ct)
    {
        if (_config.Leverage is not { } leverage || !_futures)
        {
            return;
        }

        // Before anything is sent. This venue would accept the request, grant what it allows, and trade on - so a
        // strategy written for more than it grants would run at a size it was never tested at, silently.
        IReadOnlyList<Instrument> contracts = Tradable();
        LeverageGuard.EnsureGranted(leverage, contracts, BinanceVenue.Venue.Value);

        foreach (Instrument instrument in contracts)
        {
            try
            {
                await _http.PostSignedAsync(
                    BinanceVenue.LeveragePath(_config.AccountType),
                    new Dictionary<string, string>
                    {
                        ["symbol"] = instrument.RawSymbol!.Value,
                        ["leverage"] = leverage.ToString(CultureInfo.InvariantCulture),
                    },
                    1,
                    ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Log.LogError(
                    e,
                    "Binance refused {Leverage}x on {Instrument}; it will trade at whatever the account is set to",
                    leverage,
                    instrument.Id);
            }
        }
    }

    /// <summary>
    /// The id this venue is given for an order: the engine's id with the broker prefix in front of it when one is
    /// configured, and the engine's id exactly when one is not. This venue carries a broker id by prefixing the
    /// client order id, so turning one on changes the identity of every order placed - and that id is the key
    /// reconciliation matches an order on, which is why the translation lives here, in one place, rather than at
    /// each of the six sites that send or read one.
    /// </summary>
    private string VenueOid(ClientOrderId clientOrderId) => _brokerPrefix + clientOrderId.Value;

    /// <summary>The engine's id for what the venue called an order, which is <see cref="VenueOid"/> run backwards.</summary>
    private ClientOrderId EngineId(string venueOid) =>
        new(_brokerPrefix.Length > 0 && venueOid.StartsWith(_brokerPrefix, StringComparison.Ordinal)
            ? venueOid[_brokerPrefix.Length..]
            : venueOid);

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
        lock (_rotationGate) { _rotationLifetime ??= new CancellationTokenSource(); }
        await StartUserStreamAsync(ct).ConfigureAwait(false);
        NotifyConnected();
    }

    public override async Task DisconnectAsync(CancellationToken ct)
    {
        await StopRotationAsync().ConfigureAwait(false);
        await CloseStreamAsync(ct).ConfigureAwait(false);
        NotifyDisconnected("disconnect requested");
    }

    private async Task StopRotationAsync()
    {
        Task? pending;
        CancellationTokenSource? lifetime;
        lock (_rotationGate)
        {
            lifetime = _rotationLifetime;
            _rotationLifetime = null;
            pending = _rotation;
        }
        lifetime?.Cancel();
        if (pending is not null) { await pending.ConfigureAwait(false); }
        lifetime?.Dispose();
    }

    private async Task RotateAsync(CancellationToken ct)
    {
        try
        {
            await CloseStreamAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            await StartUserStreamAsync(ct).ConfigureAwait(false);
            lock (_rotationGate)
            {
                if (_rotationLifetime is not null && !ct.IsCancellationRequested) { NotifyConnected(); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e)
        {
            Log.LogWarning(e, "Failed to renew Binance user stream");
            NotifyDisconnected("listen key renewal failed");
        }
    }

    private async Task CloseStreamAsync(CancellationToken ct)
    {
        _cts?.Cancel();
        if (_keepAlive is not null) { await _keepAlive.ConfigureAwait(false); }
        _keepAlive = null;
        _cts?.Dispose();
        _cts = null;
        if (_userStream is not null)
        {
            await _userStream.DisposeAsync().ConfigureAwait(false);
            _userStream = null;
        }

        if (_listenKey is not null)
        {
            try
            {
                string path = BinanceVenue.ListenKeyPath(_config.AccountType);
                await _http.SendKeyedAsync(HttpMethod.Delete, path, _futures ? null : new Dictionary<string, string> { ["listenKey"] = _listenKey }, ct).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                Log.LogDebug(e, "Failed to close Binance listen key");
            }

            _listenKey = null;
        }
    }

    protected override void OnDispose()
    {
        StopRotationAsync().GetAwaiter().GetResult();
        _cts?.Cancel();
        _keepAlive?.GetAwaiter().GetResult();
        _cts?.Dispose();
        _userStream?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _http.Dispose();
    }

    // ----- User data stream -----

    private async Task StartUserStreamAsync(CancellationToken ct)
    {
        if (!_futures)
        {
            await StartSpotStreamAsync(ct).ConfigureAwait(false);
            return;
        }
        string path = BinanceVenue.ListenKeyPath(_config.AccountType);
        using JsonDocument doc = await _http.SendKeyedAsync(HttpMethod.Post, path, null, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        _listenKey = doc.RootElement.Str("listenKey");
        _cts = new CancellationTokenSource();
        _keepAlive = KeepAliveLoopAsync(_cts.Token);

        _userStream = new WebSocketClient(new WebSocketClientConfig { Url = UserStreamUri(_listenKey) }, Log)
        {
            OnText = HandleUserMessageAsync,
            OnDisconnected = reason =>
            {
                NotifyDisconnected(reason);
                return Task.CompletedTask;
            },
            OnConnected = isReconnect =>
            {
                if (isReconnect)
                {
                    lock (_rotationGate)
                    {
                        if (_rotationLifetime is not null) { NotifyConnected(); }
                    }
                }

                return Task.CompletedTask;
            },
        };
        await _userStream.ConnectAsync(ct).ConfigureAwait(false);
    }

    private Uri UserStreamUri(string? key)
    {
        if (!_futures)
        {
            var origin = _config.BaseUrlWs is null or BinanceVenue.SpotWsBase
                ? BinanceVenue.SpotExecutionWsBase : _config.BaseUrlWs.TrimEnd('/');
            return new Uri(origin + "/ws-api/v3");
        }
        var route = _config.AccountType == BinanceAccountType.UsdMFutures ? "/private/ws/" : "/ws/";
        return new Uri(BinanceVenue.WsBase(_config).TrimEnd('/') + route + key);
    }

    private async Task StartSpotStreamAsync(CancellationToken ct)
    {
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _spotReady = ready;
        var stream = new WebSocketClient(new WebSocketClientConfig { Url = UserStreamUri(null) }, Log);
        _userStream = stream;
        stream.OnText = HandleUserMessageAsync;
        stream.OnConnected = _ =>
        {
            _spotSubscription = null;
            stream.SendText(_http.SpotSubscription(Interlocked.Increment(ref _spotRequest)));
            return Task.CompletedTask;
        };
        stream.OnDisconnected = reason =>
        {
            _spotSubscription = null;
            NotifyDisconnected(reason);
            return Task.CompletedTask;
        };
        try
        {
            await stream.ConnectAsync(ct).ConfigureAwait(false);
            // OnConnected runs before the receive loop. Wait outside it to avoid
            // blocking the acknowledgement that authorizes this stream.
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            _userStream = null;
            throw;
        }
    }

    private bool SpotEvent(ref JsonElement root)
    {
        if (root.Has("id"))
        {
            if (root.Long("id") != Interlocked.Read(ref _spotRequest)) { return false; }
            if (root.Long("status") != 200 || !root.TryGetProperty("result", out var result)
                || result.ValueKind != JsonValueKind.Object || !result.Has("subscriptionId"))
            {
                _spotSubscription = null;
                _spotReady?.TrySetException(new InvalidOperationException("Binance refused the spot user stream."));
                NotifyDisconnected("Spot subscription refused");
                return false;
            }
            _spotSubscription = result.Long("subscriptionId");
            if (_spotReady?.TrySetResult(true) == false) { NotifyConnected(); }
            return false;
        }
        if (_spotSubscription is not { } subscribed) { return false; }
        if (root.TryGetProperty("event", out var payload))
        {
            if (!root.Has("subscriptionId") || root.Long("subscriptionId") != subscribed) { return false; }
            root = payload;
        }
        return true;
    }

    private async Task KeepAliveLoopAsync(CancellationToken ct)
    {
        string path = BinanceVenue.ListenKeyPath(_config.AccountType);
        try
        {
            using PeriodicTimer timer = new(BinanceVenue.ListenKeyKeepAlive);
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    await _http.SendKeyedAsync(HttpMethod.Put, path, _futures || _listenKey is null ? null : new Dictionary<string, string> { ["listenKey"] = _listenKey }, ct).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    Log.LogWarning(e, "Binance listen key keep-alive failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private Task HandleUserMessageAsync(string text)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(text);
            JsonElement root = doc.RootElement;
            if (!_futures && !SpotEvent(ref root)) { return Task.CompletedTask; }
            string eventType = root.Str("e");
            switch (eventType)
            {
                case "executionReport":
                    HandleExecutionReport(root);
                    break;
                case "ALGO_UPDATE" when _futures:
                    HandleAlgoUpdate(root.GetProperty("o"), root.Ms("E"));
                    break;
                case "ORDER_TRADE_UPDATE":
                    HandleExecutionReport(root.GetProperty("o"), root.Ms("E"));
                    break;
                case "outboundAccountPosition":
                    HandleSpotBalances(root);
                    break;
                case "ACCOUNT_UPDATE":
                    HandleFuturesAccount(root);
                    break;
                case "eventStreamTerminated" when !_futures:
                    _spotSubscription = null;
                    NotifyDisconnected("Spot subscription ended");
                    _userStream?.SendText(_http.SpotSubscription(Interlocked.Increment(ref _spotRequest)));
                    break;
                case "listenKeyExpired" when _futures:
                    lock (_rotationGate)
                    {
                        if (_rotationLifetime is null || _rotation is { IsCompleted: false }
                            || (root.StrOpt("listenKey") is { } expired && expired != _listenKey)) { break; }
                        Log.LogWarning("Binance listen key expired, reconnecting user stream");
                        var token = _rotationLifetime.Token;
                        // Never dispose the socket from its own receive loop.
                        _rotation = Task.Run(() => RotateAsync(token));
                    }
                    break;
            }
        }
        catch (Exception e)
        {
            Log.LogWarning(e, "Failed to parse Binance user message");
        }

        return Task.CompletedTask;
    }

    private void HandleExecutionReport(JsonElement o, UnixNanos? eventTime = null)
    {
        // A spot report that cancels an order carries the id of the cancel request in "c" and the id of the order itself in "C".
        string? originalClientOrderId = _futures ? null : o.StrOpt("C");
        string clientOrderIdText = string.IsNullOrEmpty(originalClientOrderId) ? o.Str("c") : originalClientOrderId;
        VenueOrderId venueOrderId = new(o.Long("i").ToString(CultureInfo.InvariantCulture));
        string? symbol = o.StrOpt("s");
        Order? order = string.IsNullOrEmpty(clientOrderIdText) ? null : OrderPlacedHere(EngineId(clientOrderIdText).Value, null);
        if (order is null)
        {
            // Binance order numbers are unique within a symbol only. A cache-wide
            // lookup by venue ID can resolve to another market on the same account.
            if (string.IsNullOrEmpty(symbol)) { return; }
            var market = BinanceVenue.ToMarketKey(symbol, _config.AccountType);
            foreach (var candidate in Services.Cache.Orders(marketKey: market))
            {
                if (candidate.AccountId != AccountId) { continue; }
                if (candidate.VenueOrderId != venueOrderId)
                {
                    lock (_replaceGate)
                    {
                        if (!_futures || !_history.TryGetValue(candidate, out var linked) || linked.Child != venueOrderId) { continue; }
                    }
                }
                if (order is not null) { return; }
                order = candidate;
            }
        }
        if (order is null || (symbol is { Length: > 0 } && BinanceVenue.ToRawSymbol(order.MarketKey) != symbol))
        {
            return;
        }

        ClientOrderId clientOrderId = order.ClientOrderId;
        MarketKey marketKey = order.MarketKey;
        StrategyId strategyId = order.StrategyId;
        UnixNanos ts = eventTime ?? (o.Has("E") ? o.Ms("E") : o.Has("T") ? o.Ms("T") : Clock.Timestamp);
        string execType = o.Str("x");
        string status = o.Str("X");

        if (order.IsClosed && execType != "TRADE") { return; }
        var history = _history.GetValue(order, static _ => new StreamHistory());
        if (_futures && Conditional(order) && execType == "NEW")
        {
            // The child's ordinary NEW can race the parent's TRIGGERED event.
            lock (_replaceGate)
            {
                if (history.Child.HasValue || order.Status is OrderStatus.Triggered or OrderStatus.PartiallyFilled) { return; }
                history.Child = venueOrderId;
            }
            GenerateOrderTriggered(strategyId, marketKey, clientOrderId, venueOrderId, ts);
            return;
        }
        if (!_futures && execType == "TRADE_PREVENTION" && status is "NEW" or "PARTIALLY_FILLED")
        {
            // DECREMENT and TRANSFER can leave a resting order. A is cumulative
            // over this leg, including replayed matches. It is not a trade.
            if (!o.Has("q") || !o.Has("A") || o.DecAny("A") <= 0m
                || order.VenueOrderId is { } current && current != venueOrderId) { return; }
            var instrument = _instruments.Find(marketKey) ?? Services.Cache.Instrument(marketKey);
            if (instrument is null) { return; }
            decimal size = o.DecAny("q") - o.DecAny("A");
            lock (_replaceGate)
            {
                if (history.Terminals.Contains(venueOrderId)) { return; }
                if (history.Previous.TryGetValue(venueOrderId, out var previous)) { size += previous.Filled; }
                if (size <= order.FilledQuantity.Value || size >= order.Quantity.Value
                    || history.EffectiveSize.TryGetValue(venueOrderId, out var seen) && size >= seen) { return; }
                history.EffectiveSize[venueOrderId] = size;
            }
            GenerateOrderUpdated(strategyId, marketKey, clientOrderId, venueOrderId,
                instrument.MakeQuantity(size), order.Price, order.TriggerPrice, ts);
            return;
        }
        if (execType is "CANCELED" or "TRADE_PREVENTION" or "EXPIRED" or "REJECTED")
        {
            lock (_replaceGate)
            {
                if (execType == "CANCELED" && history.Replacing.ContainsKey(venueOrderId))
                {
                    history.Replacing[venueOrderId] ??= ts;
                    return;
                }
                if (!history.Terminals.Add(venueOrderId)) { return; }
            }
        }
        switch (execType)
        {
            case "NEW" when order.Status is OrderStatus.Submitted or OrderStatus.Initialized:
                GenerateOrderAccepted(strategyId, marketKey, clientOrderId, venueOrderId, ts);
                break;
            case "CANCELED":
                GenerateOrderCanceled(strategyId, marketKey, clientOrderId, venueOrderId, ts);
                break;
            case "TRADE_PREVENTION":
                GenerateOrderCanceled(strategyId, marketKey, clientOrderId, venueOrderId, ts);
                break;
            case "EXPIRED":
                if (status == "EXPIRED_IN_MATCH" || order is { TimeInForce: TimeInForce.Ioc or TimeInForce.Fok } || order is { IsPostOnly: true })
                {
                    GenerateOrderCanceled(strategyId, marketKey, clientOrderId, venueOrderId, ts);
                }
                else
                {
                    GenerateOrderExpired(strategyId, marketKey, clientOrderId, venueOrderId, ts);
                }

                break;
            case "REJECTED":
                GenerateOrderRejected(strategyId, marketKey, clientOrderId, o.StrOpt("r") ?? "rejected by venue", ts);
                break;
            case "TRADE":
                {
                    Instrument? instrument = _instruments.Find(marketKey) ?? Services.Cache.Instrument(marketKey);
                    if (instrument is null)
                    {
                        Log.LogWarning("Fill for unknown instrument {MarketKey}", marketKey);
                        return;
                    }

                    decimal commissionAmount = o.Has("n") ? o.Dec("n") : 0m;
                    Money commission = new(commissionAmount, CommissionCurrency(o.StrOpt("N"), instrument));
                    bool maker = o.Bool("m");
                    OrderSide side = o.Str("S") == "BUY" ? OrderSide.Buy : OrderSide.Sell;
                    OrderType type = MapOrderType(o.Str("o"), _futures);
                    var trade = new TradeId(o.Long("t").ToString(CultureInfo.InvariantCulture));
                    var size = instrument.MakeQuantity(o.Dec("l"));
                    var price = instrument.MakePrice(o.Dec("L"));
                    if (price.Value <= 0m || size.Value <= 0m) { return; }
                    var fillTime = o.Has("T") ? o.Ms("T") : ts;
                    lock (_replaceGate)
                    {
                        if (order.TradeIds.Contains(trade) || !history.Trades.Add((venueOrderId, trade))) { return; }
                    }
                    GenerateOrderFilled(strategyId, marketKey, clientOrderId, venueOrderId, null, trade, side, type,
                        size, price, instrument.QuoteCurrency, commission, maker ? LiquiditySide.Maker : LiquiditySide.Taker, fillTime);
                    break;
                }

            case "AMENDMENT":
                {
                    Instrument? instrument = _instruments.Find(marketKey) ?? Services.Cache.Instrument(marketKey);
                    if (instrument is not null)
                    {
                        GenerateOrderUpdated(strategyId, marketKey, clientOrderId, venueOrderId, instrument.MakeQuantity(o.Dec("q")),
                            o.Has("p") && o.Dec("p") > 0m ? instrument.MakePrice(o.Dec("p")) : null,
                            o.Has("sp") && o.Dec("sp") > 0m ? instrument.MakePrice(o.Dec("sp")) : null, ts);
                    }

                    break;
                }
        }
    }

    private void HandleSpotBalances(JsonElement root)
    {
        List<AccountBalance> balances = new();
        foreach (JsonElement b in root.GetProperty("B").EnumerateArray())
        {
            Currency currency = Currency.FromCode(b.Str("a"));
            decimal free = b.Dec("f");
            decimal locked = b.Dec("l");
            balances.Add(AccountBalance.Of(new Money(free + locked, currency), new Money(locked, currency)));
        }

        GenerateAccountState(balances, [], reported: true, root.Ms("E"));
    }

    private void HandleFuturesAccount(JsonElement root)
    {
        JsonElement a = root.GetProperty("a");
        List<AccountBalance> balances = new();
        foreach (JsonElement b in a.GetProperty("B").EnumerateArray())
        {
            Currency currency = Currency.FromCode(b.Str("a"));
            decimal wallet = b.Dec("wb");
            decimal cross = b.Has("cw") ? b.Dec("cw") : wallet;
            // cw is the cross wallet, not available margin. Keep the last confirmed
            // reservation until a fresh REST balance supersedes it.
            decimal held;
            lock (_accountGate) { held = _held.GetValueOrDefault(currency); }
            decimal locked = Math.Clamp(Math.Max(held, wallet - cross), 0m, Math.Max(0m, wallet));
            balances.Add(AccountBalance.Of(new Money(wallet, currency), new Money(locked, currency)));
        }

        GenerateAccountState(balances, [], reported: true, root.Ms("E"), defaultLeverage: _config.Leverage);
    }

    private async Task PublishAccountStateAsync(CancellationToken ct)
    {
        try
        {
            List<AccountBalance> balances = new();
            if (_futures)
            {
                using JsonDocument doc = await _http.GetSignedAsync(BinanceVenue.BalancePath(_config.AccountType), null, BinanceVenue.Weights.FuturesBalance, ct).ConfigureAwait(false);
                foreach (JsonElement b in doc.RootElement.EnumerateArray())
                {
                    Currency currency = Currency.FromCode(b.Str("asset"));
                    decimal balance = b.Dec("balance");
                    decimal available = b.Has("availableBalance") ? b.Dec("availableBalance") : balance;
                    decimal held = Math.Clamp(balance - available, 0m, Math.Max(0m, balance));
                    lock (_accountGate) { _held[currency] = held; }
                    balances.Add(AccountBalance.Of(new Money(balance, currency), new Money(held, currency)));
                }
            }
            else
            {
                using JsonDocument doc = await _http.GetSignedAsync(BinanceVenue.BalancePath(_config.AccountType), null, BinanceVenue.Weights.Account, ct).ConfigureAwait(false);
                foreach (JsonElement b in doc.RootElement.GetProperty("balances").EnumerateArray())
                {
                    decimal free = b.Dec("free");
                    decimal locked = b.Dec("locked");
                    Currency currency = Currency.FromCode(b.Str("asset"));
                    balances.Add(AccountBalance.Of(new Money(free + locked, currency), new Money(locked, currency)));
                }
            }

            GenerateAccountState(balances, [], reported: true, Clock.Timestamp, defaultLeverage: _futures ? _config.Leverage : null);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log.LogError(e, "Failed to load Binance account state");
        }
    }

    // ----- Commands -----

    public override async Task SubmitOrderAsync(SubmitOrder command, CancellationToken ct)
    {
        Order order = command.Order;
        Instrument? instrument = _instruments.Find(order.MarketKey) ?? Services.Cache.Instrument(order.MarketKey);
        if (instrument is null)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, $"instrument {order.MarketKey} unknown to Binance client", Clock.Timestamp);
            return;
        }

        if (order.DisplayQuantity is not null && (_futures || order.Type != OrderType.Limit))
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "Only a Binance spot limit order supports a display quantity.", Clock.Timestamp);
            return;
        }

        if (order.TimeInForce is not (TimeInForce.Gtc or TimeInForce.Ioc or TimeInForce.Fok) && !(_futures && order.TimeInForce == TimeInForce.Gtd))
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "This Binance product cannot represent the requested lifetime.", Clock.Timestamp);
            return;
        }

        if (order.IsPostOnly && (order.TimeInForce != TimeInForce.Gtc || (!_futures && order.Type != OrderType.Limit)))
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "Binance cannot preserve post-only for this lifetime and order type.", Clock.Timestamp);
            return;
        }

        if (_futures && order.Type is not (OrderType.Market or OrderType.Limit)
            && (order.TriggerType == TriggerType.Default ? _config.DefaultTriggerType : order.TriggerType)
                is not (TriggerType.Default or TriggerType.MarkPrice or TriggerType.LastPrice))
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, "Binance futures supports only mark-price or last-price triggers.", Clock.Timestamp);
            return;
        }

        if (VenueOid(order.ClientOrderId).Length > BinanceVenue.MaxClientOrderIdLength)
        {
            // The broker id prefixes the client order id here, so a long id and a long prefix together can exceed
            // what the venue accepts. Refused before it is sent, naming both parts, because the venue's own
            // rejection names neither and a person would be left looking at an id that is fine on its own.
            GenerateOrderRejected(
                order.StrategyId,
                order.MarketKey,
                order.ClientOrderId,
                $"Binance accepts client order ids of at most {BinanceVenue.MaxClientOrderIdLength} characters and "
                + $"the broker id prefix makes this one {VenueOid(order.ClientOrderId).Length}",
                Clock.Timestamp);
            return;
        }

        Dictionary<string, string>? query = BuildOrderQuery(order, instrument, out string? error);
        if (query is null)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, error ?? "unsupported order", Clock.Timestamp);
            return;
        }

        GenerateOrderSubmitted(order.StrategyId, order.MarketKey, order.ClientOrderId, Clock.Timestamp);
        try
        {
            string path = query.ContainsKey("algoType") ? AlgoPath : OrderPath;
            using JsonDocument doc = await _http.PostSignedAsync(path, query, 1, ct).ConfigureAwait(false);
            // Acceptance and fills arrive on the user stream; the REST response is used only to catch synchronous rejections.
            if (doc.RootElement.TryGetProperty("code", out JsonElement code) && code.ValueKind == JsonValueKind.Number && code.GetInt32() < 0)
            {
                GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, doc.RootElement.StrOpt("msg") ?? "rejected", Clock.Timestamp);
            }
        }
        catch (VenueHttpException e) when ((int)e.StatusCode >= 500)
        {
            await ResolveUncertainPlacementAsync(order, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            await ResolveUncertainPlacementAsync(order, ct).ConfigureAwait(false);
        }
        catch (VenueHttpException e)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, ErrorMessage(e), Clock.Timestamp);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            GenerateOrderRejected(order.StrategyId, order.MarketKey, order.ClientOrderId, e.Message, Clock.Timestamp);
        }
    }

    private async Task ResolveUncertainPlacementAsync(Order order, CancellationToken ct)
    {
        // The venue may have received the order even when its response was lost. Ask for the order and its fills
        // through normal reconciliation. A negative lookup can race a user-stream acknowledgement.
        Log.LogWarning("Binance placement of {ClientOrderId} is unconfirmed. Checking order status", order.ClientOrderId);
        try
        {
            await QueryOrderAsync(new QueryOrder(order.ModuleHostId, order.StrategyId, order.MarketKey,
                order.ClientOrderId, null, ClientId, Guid.NewGuid(), Clock.Timestamp), ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            Log.LogWarning("Binance could not confirm {ClientOrderId}. Check the venue and reconcile before retrying", order.ClientOrderId);
        }
    }

    private Dictionary<string, string>? BuildOrderQuery(Order order, Instrument instrument, out string? error)
    {
        error = null;

        // A quote quantity - "buy 100 USDT of BTC" - carries that 100 in the same field a base quantity uses, so it is
        // only safe where the venue has a field that MEANS quote. Here that is quoteOrderQty, which this venue takes
        // on a SPOT MARKET order and nowhere else. Everywhere else the number used to be sent
        // as a base size: "100 USDT of BTC" left as "100 BTC", about twenty-five thousand times the intended order.
        // A venue usually refuses that for want of balance, which is luck and not safety - on an instrument priced
        // below one it fills, and "100 USDT of DOGE" at 0.10 buys ten dollars' worth with nothing saying the size was
        // not the one asked for. Nothing upstream catches it: the risk engine reads the quantity as quote and
        // approves the size that was meant, while the adapter sends another.
        //
        // Refused by name, as Gate, Hyperliquid, Kraken, Bitget futures and KuCoin futures already do. Converting at
        // a price this client holds would be inventing a size the venue never agreed to fill at.
        if (order.IsQuoteQuantity && (_futures || order.Type != OrderType.Market))
        {
            error = $"Binance takes an order sized in the quote currency only on a spot MARKET order, and this is a "
                + $"{_config.AccountType} {order.Type}. Size it in the base currency, or send it as a spot market order.";
            return null;
        }

        Dictionary<string, string> q = new()
        {
            ["symbol"] = instrument.RawSymbol.Value,
            ["side"] = order.IsBuy ? "BUY" : "SELL",
            [_futures && Conditional(order) ? "clientAlgoId" : "newClientOrderId"] = VenueOid(order.ClientOrderId),
            ["newOrderRespType"] = "ACK",
        };

        if (order.IsQuoteQuantity && !_futures && order.Type == OrderType.Market)
        {
            q["quoteOrderQty"] = Json.Fmt(order.Quantity.Value);
        }
        else
        {
            q["quantity"] = Json.Fmt(order.Quantity.Value);
        }

        if (_futures && order.IsReduceOnly)
        {
            q["reduceOnly"] = "true";
        }

        string tif = order.TimeInForce switch
        {
            TimeInForce.Gtc => "GTC",
            TimeInForce.Ioc => "IOC",
            TimeInForce.Fok => "FOK",
            TimeInForce.Gtd when _futures => "GTD",
            _ => "GTC",
        };
        if (order.IsPostOnly)
        {
            tif = _futures ? "GTX" : "GTC";
        }

        string workingType = _futures ? (order.TriggerType == TriggerType.MarkPrice || (order.TriggerType == TriggerType.Default && _config.DefaultTriggerType == TriggerType.MarkPrice) ? "MARK_PRICE" : "CONTRACT_PRICE") : string.Empty;

        switch (order.Type)
        {
            case OrderType.Market:
                q["type"] = "MARKET";
                break;
            case OrderType.Limit:
                q["type"] = order.IsPostOnly && !_futures ? "LIMIT_MAKER" : "LIMIT";
                q["price"] = Json.Fmt(order.Price!.Value.Value);
                if (q["type"] == "LIMIT")
                {
                    q["timeInForce"] = tif;
                }

                if (order.DisplayQuantity is { } display && !_futures)
                {
                    q["icebergQty"] = Json.Fmt(display.Value);
                }

                break;
            case OrderType.StopMarket:
                q["type"] = _futures ? (order.IsBuy ? "STOP_MARKET" : "STOP_MARKET") : "STOP_LOSS";
                q[_futures ? "triggerPrice" : "stopPrice"] = Json.Fmt(order.TriggerPrice!.Value.Value);
                break;
            case OrderType.StopLimit:
                q["type"] = _futures ? "STOP" : "STOP_LOSS_LIMIT";
                q["price"] = Json.Fmt(order.Price!.Value.Value);
                q[_futures ? "triggerPrice" : "stopPrice"] = Json.Fmt(order.TriggerPrice!.Value.Value);
                q["timeInForce"] = tif;
                break;
            case OrderType.MarketIfTouched:
                q["type"] = _futures ? "TAKE_PROFIT_MARKET" : "TAKE_PROFIT";
                q[_futures ? "triggerPrice" : "stopPrice"] = Json.Fmt(order.TriggerPrice!.Value.Value);
                break;
            case OrderType.LimitIfTouched:
                q["type"] = _futures ? "TAKE_PROFIT" : "TAKE_PROFIT_LIMIT";
                q["price"] = Json.Fmt(order.Price!.Value.Value);
                q[_futures ? "triggerPrice" : "stopPrice"] = Json.Fmt(order.TriggerPrice!.Value.Value);
                q["timeInForce"] = tif;
                break;
            case OrderType.TrailingStopMarket when _futures && order is TrailingStopMarketOrder trailing:
                q["type"] = "TRAILING_STOP_MARKET";

                // This venue trails by a PERCENTAGE - callbackRate - and by nothing else. A basis-point offset is that
                // figure in different units and converts exactly; a price, a number of ticks or a tier does not, and
                // there is no reference price here to turn one into the other that would not be an invention.
                //
                // It used to send the offset unconverted for those three, so "trail 500 USDT behind" arrived as "trail
                // 500 percent", was clamped to this venue's ceiling, and the order was accepted and trailed by
                // something nobody asked for. A refusal naming both units is the only answer that leaves the caller
                // able to do something about it.
                if (trailing.TrailingOffsetType != TrailingOffsetType.BasisPoints)
                {
                    error = string.Create(
                        System.Globalization.CultureInfo.InvariantCulture,
                        $"Binance {_config.AccountType} trails by a percentage of the price and this order's offset is a ")
                        + $"{trailing.TrailingOffsetType}. Express the offset in basis points, which converts exactly, "
                        + "or place a stop and move it yourself.";
                    return null;
                }

                decimal callbackRate = trailing.TrailingOffset / Scales.BasisPointsPerPercent;
                if (callbackRate is < BinanceVenue.MinCallbackRate or > BinanceVenue.MaxCallbackRate)
                {
                    error = "Binance callbackRate must be between 0.1 and 10 percent.";
                    return null;
                }
                q["callbackRate"] = Json.Fmt(callbackRate);
                if (trailing.ActivationPrice is { } activation)
                {
                    q["activatePrice"] = Json.Fmt(activation.Value);
                }

                break;
            default:
                error = $"order type {order.Type} is not supported by Binance {_config.AccountType}";
                return null;
        }

        if (_futures && Conditional(order))
        {
            q["algoType"] = "CONDITIONAL";
            q["workingType"] = workingType;
        }

        if (order.TimeInForce == TimeInForce.Gtd && _futures && order.ExpireTime is { } expire)
        {
            q["goodTillDate"] = expire.ToMilliseconds().ToString(CultureInfo.InvariantCulture);
        }

        return q;
    }

    private static JsonElement ReplacementResult(JsonElement body) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty("data", out var data)
            && data.ValueKind == JsonValueKind.Object ? data : body;

    private VenueOrderId? CanceledWithoutReplacement(JsonElement result, VenueOrderId? old, Order order)
    {
        if (result.ValueKind != JsonValueKind.Object || result.StrOpt("cancelResult") != "SUCCESS"
            || result.StrOpt("newOrderResult") is not ("FAILURE" or "NOT_ATTEMPTED")) { return null; }

        if (!result.TryGetProperty("cancelResponse", out var cancel)) { return old; }
        if (cancel.ValueKind != JsonValueKind.Object
            || cancel.StrOpt("symbol") is { } symbol && symbol != BinanceVenue.ToRawSymbol(order.MarketKey)
            || cancel.StrOpt("origClientOrderId") is { } client && client != VenueOid(order.ClientOrderId)
            || cancel.StrOpt("status") is { } status && status != "CANCELED") { return null; }
        if (!cancel.TryGetProperty("orderId", out var id)) { return old; }
        if (!long.TryParse(id.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out long number) || number <= 0) { return null; }
        VenueOrderId confirmed = new(number.ToString(CultureInfo.InvariantCulture));
        return old.HasValue && old != confirmed ? null : confirmed;
    }

    public override async Task ModifyOrderAsync(ModifyOrder command, CancellationToken ct)
    {
        Order? order = Services.Cache.Order(command.ClientOrderId);
        if (order is null)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, command.VenueOrderId,
                "No order with this client order ID is cached.", Clock.Timestamp);
            return;
        }

        VenueOrderId? venueId = command.VenueOrderId ?? order.VenueOrderId;
        Instrument? instrument = _instruments.Find(order.MarketKey) ?? Services.Cache.Instrument(order.MarketKey);
        if (instrument is null || order.Type != OrderType.Limit)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, venueId, "only limit orders can be modified", Clock.Timestamp);
            return;
        }

        if (command.TriggerPrice is not null || (command.Quantity is null && command.Price is null))
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, venueId,
                "A limit amendment requires a quantity or price and cannot change a trigger.", Clock.Timestamp);
            return;
        }

        Quantity quantity = command.Quantity ?? order.Quantity;
        decimal priorFilled = order.FilledQuantity.Value;
        decimal? priorAverage = order.AvgPx;
        decimal remaining = quantity.Value - priorFilled;
        if (remaining <= 0m)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, venueId,
                "The amended total must exceed the quantity already filled", Clock.Timestamp);
            return;
        }

        (VenueOrderId Leg, UnixNanos Time)? canceledLeg = null;
        GenerateOrderPendingUpdate(command.StrategyId, command.MarketKey, command.ClientOrderId, venueId, Clock.Timestamp);
        try
        {
            Price price = command.Price ?? order.Price!.Value;
            if (_futures)
            {
                Dictionary<string, string> q = new()
                {
                    ["symbol"] = instrument.RawSymbol.Value,
                    [command.VenueOrderId.HasValue ? "orderId" : "origClientOrderId"] = command.VenueOrderId?.Value ?? VenueOid(order.ClientOrderId),
                    ["side"] = order.IsBuy ? "BUY" : "SELL",
                    ["quantity"] = Json.Fmt(quantity.Value),
                    ["price"] = Json.Fmt(price.Value),
                };
                using JsonDocument doc = await _http.PutSignedAsync(OrderPath, q, 1, ct).ConfigureAwait(false);
                GenerateOrderUpdated(command.StrategyId, command.MarketKey, command.ClientOrderId, venueId, quantity, price, null, Clock.Timestamp);
            }
            else
            {
                Dictionary<string, string> q = new()
                {
                    ["symbol"] = instrument.RawSymbol.Value,
                    ["side"] = order.IsBuy ? "BUY" : "SELL",
                    ["type"] = order.IsPostOnly ? "LIMIT_MAKER" : "LIMIT",
                    ["cancelReplaceMode"] = "STOP_ON_FAILURE",
                    [command.VenueOrderId.HasValue ? "cancelOrderId" : "cancelOrigClientOrderId"] = command.VenueOrderId?.Value ?? VenueOid(order.ClientOrderId),
                    // Spot replaces the resting order. The engine and the futures amend endpoint use the total.
                    ["quantity"] = Json.Fmt(remaining),
                    ["price"] = Json.Fmt(price.Value),
                    ["newClientOrderId"] = VenueOid(order.ClientOrderId),
                };
                if (!order.IsPostOnly)
                {
                    q["timeInForce"] = order.TimeInForce switch
                    {
                        TimeInForce.Gtc => "GTC",
                        TimeInForce.Ioc => "IOC",
                        TimeInForce.Fok => "FOK",
                        _ => throw new InvalidOperationException("Unsupported Binance spot replacement time in force."),
                    };
                }
                if (order.DisplayQuantity is { } display) { q["icebergQty"] = Json.Fmt(Math.Min(display.Value, remaining)); }

                // The old leg can be cancelled on the stream before the HTTP reply arrives.
                VenueOrderId? previous = order.VenueOrderId ?? command.VenueOrderId;
                var history = _history.GetValue(order, static _ => new StreamHistory());
                if (previous is { } old)
                {
                    lock (_replaceGate) { history.Replacing.Add(old, null); }
                }
                VenueOrderId? active = previous;
                VenueOrderId? confirmedByReply = null;
                try
                {
                    using var response = await _http.PostSignedAsync("/api/v3/order/cancelReplace", q, 1, ct).ConfigureAwait(false);
                    var root = ReplacementResult(response.RootElement);
                    confirmedByReply = CanceledWithoutReplacement(root, previous, order);
                    if (root.StrOpt("newOrderResult") is { } status && status != "SUCCESS"
                        || root.StrOpt("cancelResult") is { } canceled && canceled != "SUCCESS")
                    {
                        throw new InvalidOperationException("Binance did not complete the replacement.");
                    }
                    if (root.TryGetProperty("newOrderResponse", out var placed) && placed.ValueKind == JsonValueKind.Object
                        && placed.Has("orderId") && placed.Long("orderId") > 0)
                    {
                        active = new VenueOrderId(placed.Long("orderId").ToString(CultureInfo.InvariantCulture));
                        if (priorFilled > 0 && active != previous)
                        {
                            lock (_replaceGate)
                            {
                                history.Previous[active.Value] = (priorFilled, priorAverage);
                            }
                        }
                    }
                    if (previous is { } retired)
                    {
                        lock (_replaceGate)
                        {
                            history.Replacing.Remove(retired);
                            history.Terminals.Add(retired);
                        }
                    }
                }
                catch (Exception failure)
                {
                    // A partial success is normally returned as HTTP 409. It can be
                    // the sole evidence of a cancellation if the stream dropped.
                    if (failure is VenueHttpException http)
                    {
                        try
                        {
                            using var body = JsonDocument.Parse(http.Body);
                            confirmedByReply = CanceledWithoutReplacement(ReplacementResult(body.RootElement), previous, order);
                        }
                        catch (JsonException) { /* No cancellation evidence. */ }
                    }
                    if ((previous ?? confirmedByReply) is { } failed)
                    {
                        lock (_replaceGate)
                        {
                            history.Replacing.Remove(failed, out var observed);
                            if ((observed.HasValue || confirmedByReply == failed) && history.Terminals.Add(failed))
                            {
                                canceledLeg = (failed, observed ?? Clock.Timestamp);
                            }
                        }
                    }
                    throw;
                }
                GenerateOrderUpdated(command.StrategyId, command.MarketKey, command.ClientOrderId, active, quantity, price, null, Clock.Timestamp);
            }
        }
        catch (OperationCanceledException)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, venueId,
                "Modify outcome unconfirmed. Reconcile with Binance before retrying.", Clock.Timestamp);
            if (ct.IsCancellationRequested) { throw; }
        }
        catch (VenueHttpException e)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, venueId, ErrorMessage(e), Clock.Timestamp);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            GenerateOrderModifyRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, venueId, e.Message, Clock.Timestamp);
        }
        finally
        {
            // Restore the pre-amend state before applying a confirmed cancellation.
            if (canceledLeg is { } confirmed)
            {
                GenerateOrderCanceled(order.StrategyId, order.MarketKey, order.ClientOrderId, confirmed.Leg, confirmed.Time);
            }
        }
    }

    public override async Task CancelOrderAsync(CancelOrder command, CancellationToken ct)
    {
        VenueOrderId? requested = command.VenueOrderId ?? TriggeredChild(command.MarketKey, command.ClientOrderId);
        VenueOrderId? venueId = requested ?? Services.Cache.Order(command.ClientOrderId)?.VenueOrderId;
        GenerateOrderPendingCancel(command.StrategyId, command.MarketKey, command.ClientOrderId, venueId, Clock.Timestamp);
        try
        {
            var algo = AlgoIdentity(command.MarketKey, command.ClientOrderId, requested);
            var q = algo ?? new Dictionary<string, string>
            {
                ["symbol"] = BinanceVenue.ToRawSymbol(command.MarketKey),
                [requested.HasValue ? "orderId" : "origClientOrderId"] = requested?.Value ?? VenueOid(command.ClientOrderId),
            };
            using JsonDocument doc = await _http.DeleteSignedAsync(algo is null ? OrderPath : AlgoPath, q, 1, ct).ConfigureAwait(false);
            if (doc.RootElement.Has("code") && doc.RootElement.Long("code") < 0)
            {
                GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, venueId,
                    doc.RootElement.StrOpt("msg") ?? "Binance refused the cancellation.", Clock.Timestamp);
            }
            // The cancel confirmation arrives on the user stream.
        }
        catch (OperationCanceledException)
        {
            GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, venueId,
                "Cancel outcome unconfirmed. Reconcile with Binance before retrying.", Clock.Timestamp);
            if (ct.IsCancellationRequested) { throw; }
        }
        catch (VenueHttpException e)
        {
            GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, venueId, ErrorMessage(e), Clock.Timestamp);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            GenerateOrderCancelRejected(command.StrategyId, command.MarketKey, command.ClientOrderId, venueId, e.Message, Clock.Timestamp);
        }
    }

    // Keep the published entry point. Binance's symbol-wide endpoint also cancels
    // other strategies' orders. The shared path filters ownership and side first.
    public override Task CancelAllOrdersAsync(CancelAllOrders command, CancellationToken ct)
        => base.CancelAllOrdersAsync(command, ct);

    // ----- Reports -----

    public override async Task<ExecutionMassStatus?> GenerateMassStatusAsync(UnixNanos? since, CancellationToken ct)
    {
        IReadOnlyList<OrderStatusReport> orders = await GenerateOrderStatusReportsAsync(null, since, null, openOnly: true, ct).ConfigureAwait(false);
        IReadOnlyList<PositionStatusReport> positions = await GeneratePositionStatusReportsAsync(null, null, null, ct).ConfigureAwait(false);
        var markets = orders.Select(o => o.MarketKey).Concat(positions.Select(p => p.MarketKey))
            .Concat(Services.Cache.OrdersOpen(Venue).Select(o => o.MarketKey))
            .Concat(Services.Cache.PositionsOpen(Venue).Select(p => p.MarketKey)).Distinct();
        List<FillReport> fills = new();
        foreach (MarketKey marketKey in markets)
        {
            Instrument? instrument = _instruments.Find(marketKey) ?? Services.Cache.Instrument(marketKey);
            if (instrument is null || (_futures
                ? instrument is not (CryptoPerpetual or CryptoFuture) || instrument.IsInverse != (_config.AccountType == BinanceAccountType.CoinMFutures)
                : instrument.InstrumentClass != InstrumentClass.Spot)) { continue; }
            fills.AddRange(await GenerateFillReportsAsync(marketKey, null, since, null, ct).ConfigureAwait(false));
        }

        return new ExecutionMassStatus(ClientId, AccountId, Venue, orders, fills, positions, Clock.Timestamp, Guid.NewGuid());
    }

    public override async Task<OrderStatusReport?> GenerateOrderStatusReportAsync(MarketKey marketKey, ClientOrderId? clientOrderId, VenueOrderId? venueOrderId, CancellationToken ct)
    {
        venueOrderId ??= TriggeredChild(marketKey, clientOrderId);
        Dictionary<string, string> q = new() { ["symbol"] = BinanceVenue.ToRawSymbol(marketKey) };
        if (venueOrderId is { } v)
        {
            q["orderId"] = v.Value;
        }
        else if (clientOrderId is { } c)
        {
            q["origClientOrderId"] = VenueOid(c);
        }
        else
        {
            return null;
        }

        try
        {
            if (AlgoIdentity(marketKey, clientOrderId, venueOrderId) is { } algo)
            {
                using var result = await _http.GetSignedAsync(AlgoPath, algo, BinanceVenue.Weights.Order, ct).ConfigureAwait(false);
                var row = result.RootElement;
                if (row.StrOpt("symbol") != BinanceVenue.ToRawSymbol(marketKey)
                    || algo.TryGetValue("algoId", out string? number) && row.Long("algoId").ToString(CultureInfo.InvariantCulture) != number
                    || clientOrderId is { } owner && row.StrOpt("clientAlgoId") != VenueOid(owner)) { return null; }
                return await ReadAlgoAsync(row, ct).ConfigureAwait(false);
            }
            using JsonDocument doc = await _http.GetSignedAsync(OrderPath, q, BinanceVenue.Weights.Order, ct).ConfigureAwait(false);
            var report = ParseOrderReport(doc.RootElement);
            if (report is null || report.MarketKey != marketKey || (venueOrderId is { } requested && report.VenueOrderId != requested)) { return null; }
            if (clientOrderId is { } local && venueOrderId is { } known && Services.Cache.Order(local) is { } cached
                && cached.MarketKey == marketKey && cached.VenueOrderId == known)
            {
                return _futures && Conditional(cached) ? report with { ClientOrderId = local, OrderType = cached.Type }
                    : report with { ClientOrderId = local };
            }
            return report;
        }
        catch (VenueHttpException e)
        {
            Log.LogWarning("Order status query failed: {Message}", ErrorMessage(e));
            return null;
        }
    }

    public override async Task<IReadOnlyList<OrderStatusReport>> GenerateOrderStatusReportsAsync(MarketKey? marketKey, UnixNanos? start, UnixNanos? end, bool openOnly, CancellationToken ct)
    {
        List<OrderStatusReport> reports = new();
        Dictionary<(MarketKey, VenueOrderId), int> byOrder = [];

        // A triggered algo and its regular child can both appear in a snapshot.
        // Match by symbol as ordinary Binance IDs are not account-wide. Reuse
        // the actual child status and fills without a second HTTP call per row.
        async Task<OrderStatusReport?> ListedAlgoAsync(JsonElement row)
        {
            if (ActualOrderId(row, "actualOrderId") is { } child
                && row.StrOpt("clientAlgoId") is { Length: > 0 } owner
                && byOrder.TryGetValue((BinanceVenue.ToMarketKey(row.Str("symbol"), _config.AccountType), child), out int index))
            {
                reports[index] = reports[index] with { ClientOrderId = EngineId(owner), OrderType = MapOrderType(row.Str("orderType"), true) };
                return null;
            }
            return await ReadAlgoAsync(row, ct).ConfigureAwait(false);
        }

        Dictionary<string, string> q = new();
        if (marketKey is { } id)
        {
            q["symbol"] = BinanceVenue.ToRawSymbol(id);
        }

        if (openOnly)
        {
            using JsonDocument doc = await _http.GetSignedAsync(_http.Prefix + "/openOrders", q, marketKey is null ? BinanceVenue.Weights.OpenOrdersAllSymbols : BinanceVenue.Weights.OpenOrdersOneSymbol, ct).ConfigureAwait(false);
            foreach (JsonElement o in doc.RootElement.EnumerateArray())
            {
                OrderStatusReport? report = ParseOrderReport(o);
                if (report is not null)
                {
                    if (_futures) { byOrder[(report.MarketKey, report.VenueOrderId)] = reports.Count; }
                    reports.Add(report);
                }
            }

            if (_futures)
            {
                using var algos = await _http.GetSignedAsync(_http.Prefix + "/openAlgoOrders", q,
                    marketKey is null ? BinanceVenue.Weights.OpenOrdersAllSymbols : BinanceVenue.Weights.OpenOrdersOneSymbol, ct).ConfigureAwait(false);
                foreach (var row in algos.RootElement.EnumerateArray())
                {
                    if (await ListedAlgoAsync(row).ConfigureAwait(false) is { IsOpen: true } open
                        && byOrder.TryAdd((open.MarketKey, open.VenueOrderId), reports.Count))
                    {
                        reports.Add(open);
                    }
                }
            }

            return reports;
        }

        if (marketKey is null)
        {
            return reports;
        }

        // allOrders accepts at most one day on Spot and less than seven on
        // futures. Each slice is inclusive at both ends. An empty slice says
        // nothing about the next one.
        if (start > end) { return []; }
        long width = (_futures ? 7L : 1L) * 86_400_000;
        long? cursor = start?.ToMilliseconds();
        long? through = end?.ToMilliseconds() ?? (start.HasValue ? Clock.Timestamp.ToMilliseconds() : null);
        while (true)
        {
            long? until = cursor.HasValue && through.HasValue ? Math.Min(cursor.Value + width - 1, through.Value) : through;
            if (cursor > until) { break; }
            await ReadWindowAsync(cursor, until, algo: false).ConfigureAwait(false);
            if (_futures) { await ReadWindowAsync(cursor, until, algo: true).ConfigureAwait(false); }
            if (!cursor.HasValue || until == through) { break; }
            cursor = until + 1;
        }

        return reports;

        async Task ReadWindowAsync(long? from, long? to, bool algo)
        {
            string path = _http.Prefix + (algo ? "/allAlgoOrders" : "/allOrders");
            string idField = algo ? "algoId" : "orderId";
            const int pageSize = 1000;
            Dictionary<string, string> query = new(q) { ["limit"] = "1000" };
            if (from is { } first) { query["startTime"] = first.ToString(CultureInfo.InvariantCulture); }
            if (to is { } last) { query["endTime"] = last.ToString(CultureInfo.InvariantCulture); }

            long next = 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                using JsonDocument all = await _http.GetSignedAsync(path, query,
                    BinanceVenue.Weights.AllOrders, ct).ConfigureAwait(false);
                long highest = -1;
                foreach (JsonElement row in all.RootElement.EnumerateArray())
                {
                    highest = Math.Max(highest, row.Long(idField));
                    OrderStatusReport? report = algo ? await ListedAlgoAsync(row).ConfigureAwait(false) : ParseOrderReport(row);
                    if (report is not null && report.MarketKey == marketKey && !(report.TsAccepted < start || report.TsAccepted > end)
                        && !(report.TsAccepted.ToMilliseconds() < from || report.TsAccepted.ToMilliseconds() > to)
                        && byOrder.TryAdd((report.MarketKey, report.VenueOrderId), reports.Count))
                    {
                        reports.Add(report);
                    }
                }

                if (!from.HasValue || all.RootElement.GetArrayLength() < pageSize) { return; }
                if (highest < next) { throw new InvalidDataException("Binance order history cursor did not advance."); }
                next = checked(highest + 1);
                query[idField] = next.ToString(CultureInfo.InvariantCulture);
            }
        }
    }

    private OrderStatusReport? ParseOrderReport(JsonElement o)
    {
        string raw = o.Str("symbol");
        MarketKey marketKey = BinanceVenue.ToMarketKey(raw, _config.AccountType);
        Instrument? instrument = _instruments.Find(marketKey) ?? Services.Cache.Instrument(marketKey);
        if (instrument is null)
        {
            return null;
        }

        string clientId = o.StrOpt("clientOrderId") ?? string.Empty;
        decimal price = o.Has("price") ? o.Dec("price") : 0m;
        decimal stopPrice = o.Has("stopPrice") ? o.Dec("stopPrice") : 0m;
        decimal avgPx = o.Has("avgPrice") ? o.Dec("avgPrice") : 0m;
        decimal executed = o.Dec("executedQty");
        decimal cumQuote = o.Has("cummulativeQuoteQty") ? o.Dec("cummulativeQuoteQty") : 0m;
        if (avgPx == 0m && executed > 0m && cumQuote > 0m)
        {
            avgPx = cumQuote / executed;
        }

        var orderStatus = MapStatus(o.Str("status"));
        VenueOrderId venueId = new(o.Long("orderId").ToString(CultureInfo.InvariantCulture));
        decimal original = o.Dec("origQty");
        if (!_futures && o.Has("preventedQuantity"))
        {
            decimal prevented = o.DecAny("preventedQuantity");
            if (prevented > 0m && original - prevented >= executed && original > prevented) { original -= prevented; }
        }
        if (!_futures && original == 0m && executed > 0m) { original = executed; }
        if (!_futures && clientId.Length > 0 && Services.Cache.Order(EngineId(clientId)) is { } order
            && order.MarketKey == marketKey && order.AccountId == AccountId)
        {
            // Binance returns quantities for this leg alone. Retain the previous legs'
            // fills once, even when the stream has already applied a fill on this leg.
            (decimal Filled, decimal? Average) previous = default;
            lock (_replaceGate)
            {
                if (_history.TryGetValue(order, out var saved))
                {
                    saved.Previous.TryGetValue(venueId, out previous);
                    if (saved.EffectiveSize.TryGetValue(venueId, out var size) && size - previous.Filled >= executed)
                    {
                        original = Math.Min(original, size - previous.Filled);
                    }
                }
            }
            if (order.VenueOrderId == venueId && order.VenueOrderIds.Count > 1)
            {
                var earlier = order.Events.OfType<OrderFilled>().Where(e => e.VenueOrderId is { } id && id != venueId).ToArray();
                decimal volume = earlier.Sum(e => e.LastQty.Value);
                // The old leg can receive one last fill while the request is in flight.
                if (volume > previous.Filled) { previous = (volume, earlier.Sum(e => e.LastQty.Value * e.LastPx.Value) / volume); }
            }
            if (previous.Filled > 0)
            {
                avgPx = previous.Average is { } prior && (executed == 0 || avgPx > 0)
                    ? ((prior * previous.Filled) + (avgPx * executed)) / (previous.Filled + executed) : 0m;
                original += previous.Filled;
                executed += previous.Filled;
                if (orderStatus == OrderStatus.Accepted) { orderStatus = OrderStatus.PartiallyFilled; }
            }
        }

        long time = o.Has("time") ? o.Long("time") : o.Has("transactTime") ? o.Long("transactTime") : 0;
        long update = o.Has("updateTime") ? o.Long("updateTime") : time;
        bool trailing = _futures && o.Str("type") == "TRAILING_STOP_MARKET" && o.Has("priceRate") && o.DecAny("priceRate") > 0m;
        TimeInForce tif = MapTif(o.StrOpt("timeInForce"));
        UnixNanos? expiry = _futures && tif == TimeInForce.Gtd && o.TryGetProperty("goodTillDate", out JsonElement date)
            && long.TryParse(date.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out long ms)
            && ms > 0 && ms <= long.MaxValue / UnixNanos.NanosPerMillisecond
            ? UnixNanos.FromMilliseconds(ms)
            : null;
        return new OrderStatusReport(
            AccountId, marketKey, string.IsNullOrEmpty(clientId) ? null : EngineId(clientId), venueId,
            o.Str("side") == "BUY" ? OrderSide.Buy : OrderSide.Sell, MapOrderType(o.Str("type"), _futures), tif, orderStatus,
            instrument.MakeQuantity(original), instrument.MakeQuantity(executed), UnixNanos.FromMilliseconds(time), UnixNanos.FromMilliseconds(update), Clock.Timestamp, Guid.NewGuid(),
            price > 0m ? instrument.MakePrice(price) : null, stopPrice > 0m ? instrument.MakePrice(stopPrice) : null,
            _futures ? o.StrOpt("workingType") switch { "MARK_PRICE" => TriggerType.MarkPrice, "CONTRACT_PRICE" => TriggerType.LastPrice, _ => TriggerType.Default } : TriggerType.Default,
            trailing ? o.DecAny("priceRate") * Scales.BasisPointsPerPercent : null,
            trailing ? TrailingOffsetType.BasisPoints : TrailingOffsetType.Price,
            !_futures && o.Has("icebergQty") && o.DecAny("icebergQty") > 0m ? instrument.MakeQuantity(o.DecAny("icebergQty")) : null,
            avgPx > 0m ? avgPx : null, o.StrOpt("timeInForce") == "GTX" || (!_futures && o.Str("type") == "LIMIT_MAKER"), o.Bool("reduceOnly"), ExpireTime: expiry);
    }

    public override async Task<IReadOnlyList<FillReport>> GenerateFillReportsAsync(MarketKey? marketKey, VenueOrderId? venueOrderId, UnixNanos? start, UnixNanos? end, CancellationToken ct)
    {
        if (marketKey is null)
        {
            return [];
        }

        Instrument? instrument = _instruments.Find(marketKey.Value) ?? Services.Cache.Instrument(marketKey.Value);
        if (instrument is null)
        {
            return [];
        }

        if (_futures && IsAlgoId(venueOrderId)) { return []; }
        Dictionary<string, string> q = new() { ["symbol"] = instrument.RawSymbol.Value };
        if (venueOrderId is { } v)
        {
            q["orderId"] = v.Value;
        }

        if (start is { } s)
        {
            q["startTime"] = s.ToMilliseconds().ToString(CultureInfo.InvariantCulture);
        }

        if (end is { } e)
        {
            q["endTime"] = e.ToMilliseconds().ToString(CultureInfo.InvariantCulture);
        }

        string path = BinanceVenue.UserTradesPath(_config.AccountType);
        List<FillReport> fills = new();
        await foreach (var t in FillRows(path, q, start, end, ct).ConfigureAwait(false))
        {
            if (venueOrderId is { } requested && t.Long("orderId").ToString(CultureInfo.InvariantCulture) != requested.Value) { continue; }
            bool isBuyer = t.Has("isBuyer") ? t.Bool("isBuyer") : t.StrOpt("side") == "BUY";
            bool isMaker = t.Has("isMaker") ? t.Bool("isMaker") : t.Bool("maker");
            Currency commissionCurrency = CommissionCurrency(t.StrOpt("commissionAsset"), instrument);
            fills.Add(new FillReport(AccountId, marketKey.Value, new VenueOrderId(t.Long("orderId").ToString(CultureInfo.InvariantCulture)), new TradeId(t.Long("id").ToString(CultureInfo.InvariantCulture)),
                isBuyer ? OrderSide.Buy : OrderSide.Sell, instrument.MakeQuantity(t.Dec("qty")), instrument.MakePrice(t.Dec("price")), new Money(t.Dec("commission"), commissionCurrency),
                isMaker ? LiquiditySide.Maker : LiquiditySide.Taker, t.Ms("time"), Clock.Timestamp, Guid.NewGuid()));
        }

        return fills;
    }

    private static Currency CommissionCurrency(string? code, Instrument instrument) =>
        string.IsNullOrWhiteSpace(code) ? instrument.QuoteCurrency : Currency.FromCode(code);

    private async IAsyncEnumerable<JsonElement> FillRows(string path, Dictionary<string, string> query,
        UnixNanos? start, UnixNanos? end, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        const int pageSize = 1000;
        long cursor = -1;
        HashSet<long> seen = [];
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            query["limit"] = pageSize.ToString(CultureInfo.InvariantCulture);
            using JsonDocument doc = await _http.GetSignedAsync(path, query, BinanceVenue.Weights.OrderQuery, ct).ConfigureAwait(false);
            long newest = -1;
            bool pastEnd = false;
            foreach (var row in doc.RootElement.EnumerateArray())
            {
                long id = row.Long("id");
                newest = Math.Max(newest, id);
                UnixNanos at = row.Ms("time");
                if (end.HasValue && at > end.Value) { pastEnd = true; continue; }
                if ((start.HasValue && at < start.Value) || !seen.Add(id)) { continue; }
                yield return row;
            }
            if (!start.HasValue || doc.RootElement.GetArrayLength() < pageSize || pastEnd) { yield break; }
            if (newest < cursor || newest < 0) { throw new InvalidDataException("Binance trade cursor did not advance."); }
            cursor = checked(newest + 1);
            // The venue forbids fromId with the time and order filters. Keep
            // applying the original bounds to every page in the caller.
            query = new Dictionary<string, string>
            {
                ["symbol"] = query["symbol"],
                ["fromId"] = cursor.ToString(CultureInfo.InvariantCulture),
            };
        }
    }

    public override async Task<IReadOnlyList<PositionStatusReport>> GeneratePositionStatusReportsAsync(MarketKey? marketKey, UnixNanos? start, UnixNanos? end, CancellationToken ct)
    {
        if (!_futures)
        {
            return [];
        }

        Dictionary<string, string> q = new();
        if (marketKey is { } id && _config.AccountType == BinanceAccountType.UsdMFutures)
        {
            q["symbol"] = BinanceVenue.ToRawSymbol(id);
        }

        List<PositionStatusReport> reports = new();
        using JsonDocument doc = await _http.GetSignedAsync(BinanceVenue.PositionRiskPath(_config.AccountType), q, BinanceVenue.Weights.FuturesPositionRisk, ct).ConfigureAwait(false);
        foreach (JsonElement p in doc.RootElement.EnumerateArray())
        {
            decimal amount = p.Dec("positionAmt");
            if (amount == 0m)
            {
                continue;
            }

            MarketKey posId = BinanceVenue.ToMarketKey(p.Str("symbol"), _config.AccountType);
            if (marketKey.HasValue && posId != marketKey.Value) { continue; }
            Instrument? instrument = _instruments.Find(posId) ?? Services.Cache.Instrument(posId);
            if (instrument is null)
            {
                continue;
            }

            reports.Add(new PositionStatusReport(AccountId, posId, amount > 0m ? PositionSide.Long : PositionSide.Short, instrument.MakeQuantity(Math.Abs(amount)),
                p.Has("updateTime") && p.Long("updateTime") > 0 ? p.Ms("updateTime") : Clock.Timestamp, Clock.Timestamp, Guid.NewGuid(), null,
                p.Has("entryPrice") && p.DecAny("entryPrice") is > 0m and var entry ? entry : null));
        }

        return reports;
    }

    // ----- Mapping -----

    // TAKE_PROFIT is the market take-profit on spot and the limit one on futures, the same names SubmitOrder sends.
    private static OrderType MapOrderType(string type, bool futures) => type switch
    {
        "MARKET" => OrderType.Market,
        "LIMIT" or "LIMIT_MAKER" => OrderType.Limit,
        "STOP_LOSS" or "STOP_MARKET" => OrderType.StopMarket,
        "STOP_LOSS_LIMIT" or "STOP" => OrderType.StopLimit,
        "TAKE_PROFIT" => futures ? OrderType.LimitIfTouched : OrderType.MarketIfTouched,
        "TAKE_PROFIT_LIMIT" => OrderType.LimitIfTouched,
        "TAKE_PROFIT_MARKET" => OrderType.MarketIfTouched,
        "TRAILING_STOP_MARKET" => OrderType.TrailingStopMarket,
        _ => OrderType.Market,
    };

    private static TimeInForce MapTif(string? tif) => tif switch
    {
        "IOC" => TimeInForce.Ioc,
        "FOK" => TimeInForce.Fok,
        "GTD" => TimeInForce.Gtd,
        _ => TimeInForce.Gtc,
    };

    private static OrderStatus MapStatus(string status) => status switch
    {
        "NEW" => OrderStatus.Accepted,
        "PARTIALLY_FILLED" => OrderStatus.PartiallyFilled,
        "FILLED" => OrderStatus.Filled,
        "CANCELED" or "PENDING_CANCEL" => OrderStatus.Canceled,
        "REJECTED" => OrderStatus.Rejected,
        "EXPIRED" or "EXPIRED_IN_MATCH" => OrderStatus.Expired,
        "NEW_INSURANCE" or "NEW_ADL" => OrderStatus.Accepted,
        _ => OrderStatus.Accepted,
    };

    private static string ErrorMessage(VenueHttpException e)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(e.Body);
            return doc.RootElement.StrOpt("msg") ?? e.Message;
        }
        catch (JsonException)
        {
            return e.Message;
        }
    }
}

public sealed class BinanceExecutionClientFactory : IExecutionClientFactory
{
    public string Name => "BINANCE";

    public Type ConfigType => typeof(BinanceExecutionClientConfig);

    public IExecutionClient Create(ClientId clientId, ExecutionClientConfig config, TradingRuntimeServices services) =>
        new BinanceExecutionClient(clientId, (BinanceExecutionClientConfig)config, services);
}

/// <summary>
/// Registers the Binance factories with a plugin registry.
/// </summary>
public sealed class BinancePlugin : Core.Plugins.IPlugin, Core.Adapters.IVenuePlugin
{
    public string Id => "bytex.binance";

    /// <summary>
    /// Binance as three market families. Spot, USD-margined futures and coin-margined futures differ in
    /// every fact here - where they answer, what they charge, what they publish - which is why none of it is stated
    /// for "Binance". The two futures families differ from each other in most of them as well, and by more than
    /// their address: their fee schedules, their datasets and the classes they hold are all their own.
    /// </summary>
    public Core.Adapters.VenueDescriptor Describe() => new()
    {
        Venue = BinanceVenue.Venue,
        DisplayName = "Binance",

        // The id prefixes the client order id, which is the key reconciliation matches an order on: turning one on
        // changes the identity of every order placed afterwards, so it needs a reconciliation test of its own.
        BrokerTag = Core.Adapters.BrokerTag.ClientOrderIdPrefix,
        BrokerProgramme = Core.Adapters.BrokerProgramme.Carried,
        Families =
        [
            new Core.Adapters.VenueFamily
            {
                Name = "spot",
                InstrumentClasses = [InstrumentClass.Spot],
                PaysFunding = false,
                Collateral = VenueCollateral.None,
                HttpBase = BinanceVenue.SpotHttpBase,
                WsBase = BinanceVenue.SpotWsBase,
                ExecutionWsBase = BinanceVenue.SpotExecutionWsBase,
                Key = BinanceKey,
                Config = new Dictionary<string, string> { ["accountType"] = nameof(BinanceAccountType.Spot) },
                DefaultFees = new Core.Adapters.VenueFees(BinanceVenue.SpotMakerFee, BinanceVenue.SpotTakerFee),

                // Spot answers 404 for the book ticker archive: the root is right and the dataset is not there.
                FreeDatasets = [new Core.Adapters.VenueDataset("trades", "https://data.binance.vision/data/spot/daily/trades")],
                Capabilities = new Core.Adapters.VenueCapabilities
                {
                    LoadOneInstrument = true,
                    ListInstruments = true,
                    BarHistory = true,

                    // Spot pays no funding, so there is none to fetch.
                    FundingHistory = false,
                    MarketData = true,
                    Execution = true,

                    // Through the venue's cancel-replace, which is an amend from a caller's point of view.
                    AmendOrders = true,
                },
            },
            new Core.Adapters.VenueFamily
            {
                Name = "usdm-futures",
                InstrumentClasses = [InstrumentClass.Swap, InstrumentClass.Future],
                PaysFunding = true,
                Collateral = VenueCollateral.Quote,
                HttpBase = BinanceVenue.UsdMFuturesHttpBase,
                WsBase = BinanceVenue.UsdMFuturesWsBase,
                Key = BinanceKey,
                Config = new Dictionary<string, string> { ["accountType"] = nameof(BinanceAccountType.UsdMFutures) },
                DefaultFees = new Core.Adapters.VenueFees(BinanceVenue.UsdMFuturesMakerFee, BinanceVenue.UsdMFuturesTakerFee),
                FreeDatasets =
                [
                    new Core.Adapters.VenueDataset("trades", "https://data.binance.vision/data/futures/um/daily/trades"),
                    new Core.Adapters.VenueDataset("bookTicker", "https://data.binance.vision/data/futures/um/daily/bookTicker"),
                ],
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
            new Core.Adapters.VenueFamily
            {
                Name = "coinm-futures",

                // Both classes, from the venue's own contractType field: 20 of its 30 contracts are PERPETUAL and
                // the other 10 are CURRENT_QUARTER or NEXT_QUARTER, measured 2026-09-25.
                InstrumentClasses = [InstrumentClass.Swap, InstrumentClass.Future],

                // Its perpetuals are, and its quarterlies are not - a contract that delivers converges by
                // delivering. The family is charged funding because it holds perpetuals, which is what this field
                // means; the dated contracts answering an empty funding history is that same fact from the
                // instrument's side rather than a gap in the fetch.
                PaysFunding = true,
                Collateral = VenueCollateral.Base,
                HttpBase = BinanceVenue.CoinMFuturesHttpBase,
                WsBase = BinanceVenue.CoinMFuturesWsBase,

                // The same two variables as the venue's other families. Measured only as far as an unauthenticated
                // caller can: the coin-margined host accepts the same X-MBX-APIKEY header and the same HMAC-SHA256
                // query signature, and refuses a malformed key with the same -2014 as the other two, so there is no
                // third part and no separate issuance to declare.
                Key = BinanceKey,
                Config = new Dictionary<string, string> { ["accountType"] = nameof(BinanceAccountType.CoinMFutures) },

                // Cheaper than the USD-margined market on this venue's own published schedule, which is why the two
                // futures families cannot share one figure.
                DefaultFees = new Core.Adapters.VenueFees(BinanceVenue.CoinMFuturesMakerFee, BinanceVenue.CoinMFuturesTakerFee),

                // Its own archive, under cm rather than um, listed and confirmed to hold files on 2026-09-25: 272
                // contracts under daily trades and daily klines, and dated ones among them going back to 2020.
                FreeDatasets =
                [
                    new Core.Adapters.VenueDataset("trades", "https://data.binance.vision/data/futures/cm/daily/trades"),
                    new Core.Adapters.VenueDataset("bookTicker", "https://data.binance.vision/data/futures/cm/daily/bookTicker"),
                ],
                Capabilities = new Core.Adapters.VenueCapabilities
                {
                    LoadOneInstrument = true,
                    ListInstruments = true,
                    BarHistory = true,
                    FundingHistory = true,
                    MarketData = true,
                    Execution = true,

                    // This family serves the venue's order-modify endpoint, which was established the only way an
                    // unauthenticated caller can: a PUT to it and a read of orderAmendment are refused for the key
                    // rather than for the route, where a path this venue does not serve - /dapi/v2/balance, say -
                    // answers with an HTML error page instead.
                    AmendOrders = true,
                },
            },
        ],
    };

    private static Core.Adapters.VenueKey BinanceKey => new()
    {
        Parts =
        [
            new Core.Adapters.VenueKeyPart("API key", BinanceVenue.EnvApiKey, Secret: false),
            new Core.Adapters.VenueKeyPart("API secret", BinanceVenue.EnvApiSecret, Secret: true),
        ],
    };

    public string Version => typeof(BinancePlugin).Assembly.GetName().Version?.ToString() ?? "0";

    public void Register(Core.Plugins.IPluginRegistry registry)
    {
        registry.AddDataClientFactory(new BinanceDataClientFactory());
        registry.AddExecutionClientFactory(new BinanceExecutionClientFactory());
    }
}
