using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bytex.Core.Caching;
using Bytex.Core.Common;
using Bytex.Core.Messaging;
using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Commands;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Model.Positions;
using Bytex.Core.Portfolios;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Bytex.Core.Engines;

public sealed record OrderPolicyConfig
{
    /// <summary>Skip all checks (for trusted environments and some tests).</summary>
    public bool Bypass { get; init; }

    /// <summary>Maximum number of orders per <see cref="OrderRateInterval"/>.</summary>
    public int MaxOrderSubmitRate { get; init; } = 100;

    public TimeSpan OrderRateInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>Maximum number of modify commands per <see cref="OrderRateInterval"/>.</summary>
    public int MaxOrderModifyRate { get; init; } = 100;

    /// <summary>Maximum notional per order by instrument, in the instrument's cost currency.</summary>
    public IReadOnlyDictionary<MarketKey, decimal> MaxNotionalPerOrder { get; init; } = new Dictionary<MarketKey, decimal>();

    /// <summary>Reject buy orders on cash accounts when free balance cannot cover them.</summary>
    public bool CheckCashBalance { get; init; } = true;

    /// <summary>
    /// Reject orders on margin accounts when the free balance cannot post the initial margin they need. On for the
    /// same reason the cash check is on: an engine that lets a node submit what its account cannot hold leaves the
    /// refusal to the venue, or worse, to a position nobody can carry. Turn it off for a venue that judges margin
    /// itself and is the only one that knows its own rules.
    /// </summary>
    public bool CheckMargin { get; init; } = true;

    /// <summary>
    /// What the account may lose, carry and have going at once. Nothing here is on until it is set, and a host may
    /// replace the whole of it while the node runs through <see cref="OrderPolicy.SetLimits"/>.
    /// </summary>
    public RiskLimits Limits { get; init; } = new();

    /// <summary>
    /// How often the open-loss watch may run. It is driven by the prices the engine sees, and a busy venue sends
    /// thousands of them a second, so the interval bounds the work: a second of the engine's own clock, which is
    /// simulated time in a backtest and therefore the same every run. Zero watches on every price.
    /// </summary>
    public TimeSpan LossWatchInterval { get; init; } = TimeSpan.FromSeconds(1);

    public bool LogDenials { get; init; } = true;
}

/// <summary>What the engine does to itself when a loss limit is reached.</summary>
public enum LossLimitBreach
{
    /// <summary>
    /// Deny the orders that would add while the loss stands at the limit, and judge the next order on its own merits.
    /// A loss that recovers, or a period that rolls, lets the next order through with nothing else happening.
    /// </summary>
    DenyAdds,

    /// <summary>
    /// Stop the engine trading, and leave it stopped: nothing that would add gets through until a host resumes it,
    /// whatever the loss does afterwards, and a new period does not release it either - the engine never starts
    /// trading again by itself. Orders that get a position out are still allowed, because a switch that trapped
    /// someone in a losing position would be worse than no switch at all.
    /// </summary>
    StopTrading,

    /// <summary>
    /// Stop trading as <see cref="StopTrading"/> does, and close what is open: every working order of every strategy
    /// is cancelled and every open position is sent a reduce-only market order. The account stops losing on the
    /// position that breached the limit, which stopping alone does not do - a stopped node holds what it held and goes
    /// on holding it until a person closes it.
    /// <para>
    /// Not the default, and never will be: closing someone's position without being asked is the one thing a limit
    /// must not do on its own. A host says so, in its configuration, over the control channel or on the command line.
    /// </para>
    /// </summary>
    Flatten,
}

/// <summary>Where a stop-at-drawdown limit measures the fall from.</summary>
public enum DrawdownBaseline
{
    /// <summary>The fall since the current daily window opened.</summary>
    Day,

    /// <summary>The fall since the node started.</summary>
    SinceStart,

    /// <summary>The fall from the highest mark since the node started.</summary>
    SinceHigh,
}

/// <summary>
/// A limit the risk engine measures in money. It is either a fixed amount, which is only ever compared with a figure
/// in its own currency, or a percentage of the equity the account held when the period opened, which keeps its meaning
/// as the account grows. One or the other: a limit that says both, or neither, is not a limit.
/// </summary>
[JsonConverter(typeof(RiskLimit.Converter))]
public sealed record RiskLimit
{
    private RiskLimit()
    {
    }

    /// <summary>What the account may lose, or carry, in one currency.</summary>
    public static RiskLimit Of(Money amount) => amount.Amount > 0m
        ? new RiskLimit { Amount = amount }
        : throw new ArgumentOutOfRangeException(nameof(amount), amount, "A limit is above zero.");

    /// <summary>The same, as a percentage of the equity the account held when the current period opened.</summary>
    public static RiskLimit PercentOfEquity(decimal percent) => percent > 0m
        ? new RiskLimit { Percent = percent }
        : throw new ArgumentOutOfRangeException(nameof(percent), percent, "A limit is above zero.");

    public Money? Amount { get; private init; }

    public decimal? Percent { get; private init; }

    /// <summary>
    /// The limit as an amount of <paramref name="currency"/>: itself when it is set in that currency, the percentage
    /// applied to <paramref name="equity"/> when it is a percentage, and null when neither can be answered - a limit
    /// set in another currency, or a percentage of an equity the account does not report.
    /// </summary>
    public Money? In(Currency currency, Money? equity)
    {
        if (Amount is { } amount)
        {
            return amount.Currency.Equals(currency) ? amount : null;
        }

        return equity is { } e && e.Currency.Equals(currency) && Percent is { } percent
            ? new Money(e.Amount * percent / PercentDivisor, currency)
            : null;
    }

    /// <summary>
    /// The limit as text: "1000.00 USDT" for an amount, "5%" for a share of equity. A limit a host can write in a
    /// configuration file, send over the control channel and pass on a command line is the same limit everywhere.
    /// </summary>
    public override string ToString() => Amount is { } amount
        ? amount.ToString()
        : Percent!.Value.ToString(CultureInfo.InvariantCulture) + "%";

    /// <summary>Reads what <see cref="ToString"/> writes: "&lt;amount&gt; &lt;currency&gt;", or a percentage.</summary>
    public static RiskLimit Parse(string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        string trimmed = text.Trim();
        return trimmed.EndsWith('%')
            ? PercentOfEquity(decimal.Parse(trimmed[..^1].Trim(), NumberStyles.Number & ~NumberStyles.AllowThousands, CultureInfo.InvariantCulture))
            : Of(Money.Parse(trimmed));
    }

    public static bool TryParse(string? text, out RiskLimit? limit)
    {
        try
        {
            limit = text is null ? null : Parse(text);
            return limit is not null;
        }
        catch (Exception e) when (e is FormatException or ArgumentException or OverflowException)
        {
            limit = null;
            return false;
        }
    }

    private sealed class Converter : JsonConverter<RiskLimit>
    {
        public override RiskLimit? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null) { return null; }
            if (reader.TokenType == JsonTokenType.String && TryParse(reader.GetString(), out var limit)) { return limit; }
            throw new JsonException("A risk limit must be a positive money amount or percentage.");
        }

        public override void Write(Utf8JsonWriter writer, RiskLimit value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.ToString());
    }

    private const decimal PercentDivisor = 100m;
}

/// <summary>
/// What an account may lose, what it may carry, and how much it may have going at once. Every one of them is off
/// until it is set, so a node that says nothing about risk behaves as it always did. They travel together because a
/// host sets them together: once in the node's configuration, or over the control channel while it runs.
/// </summary>
public sealed record RiskLimits
{
    /// <summary>
    /// The most that may be lost inside one <see cref="LossPeriod"/> before orders that would add are denied. What
    /// has been realised and what the open positions are down both count, because a position held through a fall
    /// costs the account exactly as much as one that was closed in it, and the engine watches that figure between
    /// fills rather than only when an order arrives. Orders that reduce are always allowed: a limit that stopped
    /// someone getting out would be a trap.
    /// </summary>
    public RiskLimit? MaxLossPerPeriod { get; init; }

    /// <summary>
    /// What reaching <see cref="MaxLossPerPeriod"/> does. Stopping is the default: a limit that only denied the order
    /// in front of it would report the loss rather than protect the account, because the next order, and the one
    /// after, would each be judged as if nothing had happened. <see cref="LossLimitBreach.Flatten"/> also closes what
    /// is open, which has to be asked for.
    /// </summary>
    public LossLimitBreach OnLossLimit { get; init; } = LossLimitBreach.StopTrading;

    /// <summary>
    /// The window <see cref="MaxLossPerPeriod"/> is measured over. Periods are aligned to the epoch rather than to
    /// when the engine happened to start, so a day is a UTC day and a restart lands in the period it belongs to.
    /// </summary>
    public TimeSpan LossPeriod { get; init; } = TimeSpan.FromDays(1);

    /// <summary>
    /// How far after 00:00 UTC the daily window resets. Zero is 00:00 UTC. The window stays <see cref="LossPeriod"/> long.
    /// </summary>
    public TimeSpan LossReset { get; init; } = TimeSpan.Zero;

    /// <summary>
    /// Stop when the account has fallen this far from <see cref="DrawdownBaseline"/>. A percentage uses the equity at
    /// that baseline. Off until it is set.
    /// </summary>
    public RiskLimit? MaxDrawdown { get; init; }

    /// <summary>Where <see cref="MaxDrawdown"/> measures the fall from. The current day, unless a launch says otherwise.</summary>
    public DrawdownBaseline DrawdownBaseline { get; init; } = DrawdownBaseline.Day;

    /// <summary>The most exposure the account may carry at once, the order being judged included.</summary>
    public RiskLimit? MaxExposure { get; init; }

    /// <summary>
    /// The largest position a node may hold, in base-asset units, per instrument id. An order that would add past the
    /// cap is denied. An order that only reduces is left alone.
    /// </summary>
    public IReadOnlyDictionary<string, decimal>? MaxPositionBase { get; init; }

    /// <summary>The most open positions the account may hold on one instrument at once.</summary>
    public int? MaxOpenPositionsPerInstrument { get; init; }

    /// <summary>The most distinct instruments with open or reserved positions across the account.</summary>
    public int? MaxOpenPositions { get; init; }

    /// <summary>The most orders the account may have working on one instrument at once.</summary>
    public int? MaxWorkingOrdersPerInstrument { get; init; }

    /// <summary>The most orders the account may have working across every instrument at once.</summary>
    public int? MaxWorkingOrders { get; init; }

    /// <summary>Whether anything is set at all: an engine with nothing to enforce does not look at the portfolio.</summary>
    public bool IsEmpty =>
        MaxLossPerPeriod is null && MaxDrawdown is null && MaxExposure is null && MaxOpenPositionsPerInstrument is null
        && MaxOpenPositions is null && MaxWorkingOrdersPerInstrument is null && MaxWorkingOrders is null
        && (MaxPositionBase is null || MaxPositionBase.Count == 0);
}


/// <summary>
/// Validates trading commands before they reach the execution engine.
/// </summary>
public sealed class OrderPolicy : Component
{
    private readonly IMessageBus _bus;
    private readonly Cache _cache;
    private readonly IPortfolio _portfolio;
    private readonly OrderPolicyConfig _config;
    private RiskLimits _limits;
    private readonly Queue<UnixNanos> _submitTimes = new();
    private readonly HashSet<ClientOrderId> _dispatchedOrders = new();
    private readonly HashSet<ClientOrderId> _releasedOrders = new();
    private readonly Queue<UnixNanos> _modifyTimes = new();

    /// <summary>What each venue's realised PnL and equity were when the current loss period opened.</summary>
    private readonly Dictionary<Venue, PeriodMark> _marks = new();

    /// <summary>Where each venue stood when the node started. It does not roll when the day does.</summary>
    private readonly Dictionary<Venue, PeriodMark> _start = new();

    /// <summary>The highest profit mark seen since the node started, per venue and currency.</summary>
    private readonly Dictionary<(Venue Venue, Currency Currency), Level> _high = new();

    /// <summary>The period the engine began its life in; what happened before that belongs to no period it measures.</summary>
    private long? _startedPeriod;

    /// <summary>When the open-loss watch last ran, so that a stream of prices cannot turn it into the hot path.</summary>
    private UnixNanos? _lastWatch;

    /// <summary>The period in which the engine last stopped its own trading: it does that once per period, not once per price.</summary>
    private long? _stoppedPeriod;

    public OrderPolicy(IMessageBus bus, Cache cache, IPortfolio portfolio, OrderPolicyConfig? config = null)
        : base(new ComponentId("OrderPolicy"))
    {
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(portfolio);
        _bus = bus;
        _cache = cache;
        _portfolio = portfolio;
        _config = config ?? new OrderPolicyConfig();
        _limits = _config.Limits;
        RegisterEndpoint(_bus, Endpoints.OrderPolicyExecute, Execute);

        // Keep the period boundary independent of whether the operator has set a loss limit yet.
        foreach (string topic in WatchedTopics)
        {
            _bus.Subscribe(topic, OnPriceSeen);
        }
    }

    public OrderPolicyConfig Config => _config;

    /// <summary>What the engine is enforcing now, which is what the node was configured with until a host replaces it.</summary>
    public RiskLimits Limits => _limits;

    /// <summary>
    /// Replaces the limits while the engine runs: how a host applies a limit to a node it did not start, without
    /// restarting anything. What the period has already lost is not forgotten - a limit set at noon is measured
    /// against the same day - and nothing else about the configuration changes.
    /// </summary>
    public void SetLimits(RiskLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        _limits = limits;
        Log.LogWarning("Risk limits set: loss {Loss} per {Period}, exposure {Exposure}, positions {PositionsPerInstrument}/{Positions}, orders {OrdersPerInstrument}/{Orders}",
            limits.MaxLossPerPeriod, limits.LossPeriod, limits.MaxExposure, limits.MaxOpenPositionsPerInstrument, limits.MaxOpenPositions,
            limits.MaxWorkingOrdersPerInstrument, limits.MaxWorkingOrders);
    }

    public TradingState TradingState { get; private set; } = TradingState.Active;

    public bool IsBypassed => _config.Bypass;

    public long CommandCount { get; private set; }

    public long DeniedCount { get; private set; }

    /// <summary>Orders denied because the realised loss of the period had reached <see cref="RiskLimits.MaxLossPerPeriod"/>.</summary>
    public long LossLimitDeniedCount { get; private set; }

    /// <summary>Orders denied because they would have carried the account past <see cref="RiskLimits.MaxExposure"/>.</summary>
    public long ExposureLimitDeniedCount { get; private set; }

    /// <summary>Orders denied because they would have taken the account past a position or working-order cap.</summary>
    public long CapDeniedCount { get; private set; }

    /// <summary>Orders denied because the account's free balance could not post the margin they need.</summary>
    public long MarginDeniedCount { get; private set; }

    /// <summary>How many times the engine has stopped its own trading because a loss limit was reached.</summary>
    public long LossLimitStoppedCount { get; private set; }

    /// <summary>How many positions the engine has sent a closing order for because a loss limit was reached.</summary>
    public long LossLimitFlattenedCount { get; private set; }

    /// <summary>How many times the open-loss watch has run: what the engine looked at between fills.</summary>
    public long LossWatchCount { get; private set; }

    public void SetTradingState(TradingState state)
    {
        TradingState = state;
        Log.LogWarning("Trading state set to {State}", state);
    }

    private long? _observedPeriod;

    protected override void OnStart()
    {
        if (_startedPeriod is not null)
        {
            return;
        }

        _startedPeriod = PeriodOf(Clock.Timestamp);
        foreach (Venue venue in _cache.Accounts().Select(a => a.Id.Venue)
            .Concat(_cache.Positions().Select(p => p.MarketKey.Venue)).Distinct())
        {
            MarkFor(venue, restored: true);
        }
    }

    protected override void OnReset()
    {
        _submitTimes.Clear();
        _dispatchedOrders.Clear();
        _releasedOrders.Clear();
        _modifyTimes.Clear();
        CommandCount = 0;
        DeniedCount = 0;
        _limits = _config.Limits;
        LossLimitDeniedCount = 0;
        ExposureLimitDeniedCount = 0;
        CapDeniedCount = 0;
        MarginDeniedCount = 0;
        _marks.Clear();
        _start.Clear();
        _high.Clear();
        _observedPeriod = null;
        LastLossStopReason = null;
        _startedPeriod = null;
        _lastWatch = null;
        _stoppedPeriod = null;
        LossLimitStoppedCount = 0;
        LossLimitFlattenedCount = 0;
        LossWatchCount = 0;
        TradingState = TradingState.Active;
    }

    public void Execute(object message)
    {
        CommandCount++;
        switch (message)
        {
            case ReleaseHeldOrder release:
                HandleSubmitOrder(release.Command, release: true);
                break;
            case SubmitOrder submit:
                HandleSubmitOrder(submit);
                break;
            case SubmitOrderList list:
                HandleSubmitOrderList(list);
                break;
            case ModifyOrder modify:
                HandleModifyOrder(modify);
                break;
            case TradingCommand other:
                Forward(other);
                break;
            default:
                Log.LogError("OrderPolicy cannot handle {MessageType}", message.GetType().Name);
                break;
        }
    }

    private bool HandleSubmitOrder(SubmitOrder command, bool emergencyClose = false, bool release = false)
    {
        Order order = command.Order;
        bool valid = release
            ? ReferenceEquals(_cache.Order(order.ClientOrderId), order) &&
                (order.Status == OrderStatus.Released || (order.Status == OrderStatus.Initialized && order.ParentOrderId is not null)) &&
                _releasedOrders.Add(order.ClientOrderId)
            : IsNewOrder(order);
        if (!valid || order.ModuleHostId != command.ModuleHostId || order.StrategyId != command.StrategyId)
        {
            RejectDuplicateOrInvalid(order);
            return false;
        }

        if (_config.Bypass)
        {
            Forward(command);
            return true;
        }

        if (TradingState == TradingState.Halted)
        {
            Deny(order, "TRADING_HALTED");
            return false;
        }

        Instrument? instrument = _cache.Instrument(order.MarketKey);
        if (instrument is null)
        {
            Deny(order, $"Instrument {order.MarketKey} not found in cache");
            return false;
        }

        bool scheduledParent = command.OrderScheduleId is not null && order.ExecSpawnId is null;
        string? reason = CheckReduction(instrument, order, command.PositionId, command.ClientId) ?? TrimToMaxPosition(instrument, order, command.ClientId) ?? CheckOrder(instrument, order, target: command.PositionId, clientId: command.ClientId, scheduledParent: scheduledParent) ?? CheckLimits(instrument, order, clientId: command.ClientId) ?? CheckCaps(instrument, order, clientId: command.ClientId);
        if (reason is not null)
        {
            Deny(order, reason);
            return false;
        }

        if (!emergencyClose && !CheckRate(_submitTimes, _config.MaxOrderSubmitRate))
        {
            Deny(order, $"Exceeded max order submit rate of {_config.MaxOrderSubmitRate} per {_config.OrderRateInterval}");
            return false;
        }

        Forward(command);
        return true;
    }

    internal bool SimulatedBacktest { get; init; }

    internal Func<StrategyId, StrategyConfig?>? StrategySettings { get; set; }

    internal Func<ClientId?, Venue, AccountId?>? ResolveAccount { get; set; }

    internal Func<StrategyId, ClientId?, Venue, OmsType>? ResolveOrderOms { get; set; }

    private Account? AccountFor(Venue venue, ClientId? clientId) =>
        ResolveAccount?.Invoke(clientId, venue) is { } account ? _cache.Account(account) : _cache.AccountForVenue(venue);

    // Only the simulated venue checks the pair as an atomic inventory claim.
    // All real execution paths keep the full per-order reservation.
    private static bool IsExitPair(IReadOnlyList<Order> orders) =>
        orders is [var first, var second] &&
        first.Contingency is ContingencyType.Oco or ContingencyType.Ouo &&
        second.Contingency == first.Contingency &&
        first.ModuleHostId == second.ModuleHostId && first.StrategyId == second.StrategyId &&
        first.MarketKey == second.MarketKey && first.IsSell && second.IsSell &&
        !first.IsQuoteQuantity && !second.IsQuoteQuantity &&
        first.OrderListId is not null && second.OrderListId == first.OrderListId &&
        first.ClientOrderId != second.ClientOrderId &&
        first.LinkedOrderIds is [var other] && other == second.ClientOrderId &&
        second.LinkedOrderIds is [var parent] && parent == first.ClientOrderId;

    private bool IsNewOrder(Order order) => order.Status == OrderStatus.Initialized &&
        !_dispatchedOrders.Contains(order.ClientOrderId) && (_cache.Order(order.ClientOrderId) is not { } cached || ReferenceEquals(cached, order));

    private void RejectDuplicateOrInvalid(Order order)
    {
        if (IsNewOrder(order))
        {
            Deny(order, "INVALID_ORDER_IDENTITY");
            return;
        }

        // A replay must not deny the original order in the execution cache.
        DeniedCount++;
        Log.LogWarning("Rejected duplicate or non-initial order {ClientOrderId}", order.ClientOrderId);
    }

    private void HandleSubmitOrderList(SubmitOrderList command)
    {
        var legs = command.OrderList.Orders;
        if (legs.Any(leg => !IsNewOrder(leg) || leg.ModuleHostId != command.ModuleHostId ||
            leg.StrategyId != command.StrategyId || leg.MarketKey.Venue != command.MarketKey.Venue) ||
            legs.Select(leg => leg.ClientOrderId).Distinct().Count() != legs.Count)
        {
            foreach (Order leg in legs.DistinctBy(leg => leg.ClientOrderId)) { RejectDuplicateOrInvalid(leg); }
            return;
        }

        if (_config.Bypass)
        {
            Forward(command);
            return;
        }

        if (TradingState == TradingState.Halted)
        {
            foreach (Order order in command.OrderList.Orders)
            {
                Deny(order, "TRADING_HALTED");
            }

            return;
        }

        // A list is judged order by order against what the ones before it in the same list would already have added,
        // so a list cannot walk past a limit or a cap one small order at a time.
        Pending pending = new() { SharedExitInventory = SimulatedBacktest && IsExitPair(command.OrderList.Orders) };
        foreach (Order order in command.OrderList.Orders)
        {
            Instrument? instrument = _cache.Instrument(order.MarketKey);
            pending.Reversal = null;
            string? reason = instrument is null ? $"Instrument {order.MarketKey} not found in cache"
                : CheckReduction(instrument, order, command.PositionId, command.ClientId)
                    ?? ProjectListReduction(instrument, order, command, pending)
                    ?? TrimToMaxPosition(instrument, order, command.ClientId, pending)
                    ?? CheckOrder(instrument, order, pending, command.PositionId, command.ClientId,
                        scheduledParent: order.ExecSpawnId is null && order.ParentOrderId is null &&
                            (order.OrderScheduleId is not null || (order == command.OrderList.First && command.OrderScheduleId is not null)))
                    ?? CheckLimits(instrument, order, pending, command.ClientId)
                    ?? CheckCaps(instrument, order, pending, command.ClientId);
            if (reason is null && instrument is not null && !order.IsReduceOnly &&
                (pending.Reversal is not null || !WouldReduce(order, command.ClientId)))
            {
                pending.Add(instrument.Id, ExposureChange(instrument, order, pending), _cache.PositionsOpenCount(marketKey: instrument.Id) == 0);
            }

            if (reason is not null)
            {
                foreach (Order o in command.OrderList.Orders)
                {
                    Deny(o, reason);
                }

                return;
            }
        }

        if (!CheckRate(_submitTimes, _config.MaxOrderSubmitRate))
        {
            foreach (Order o in command.OrderList.Orders)
            {
                Deny(o, $"Exceeded max order submit rate of {_config.MaxOrderSubmitRate} per {_config.OrderRateInterval}");
            }

            return;
        }

        Forward(command);
    }

    private string? ProjectListReduction(Instrument instrument, Order order, SubmitOrderList command, Pending pending)
    {
        if (pending.SharedExitInventory || order.ParentOrderId is not null) { return null; }

        decimal held = command.PositionId is { } target && _cache.Position(target) is { } position
            ? position.SignedQuantity : Holding(instrument, command.ClientId);
        if (!Opposes(order, held)) { return null; }

        decimal contracts = order.Quantity.Value;
        if (order.IsQuoteQuantity)
        {
            if (ReferencePrice(order) is not { Value: > 0m } price || instrument.Multiplier.IsZero) { return null; }
            contracts /= instrument.Multiplier.Value * (instrument.IsInverse ? 1m : price.Value);
        }

        // Independent reductions consume the same starting inventory. Only the excess opens the other side.
        var key = (order.MarketKey, order.Side);
        decimal used = pending.Reductions.GetValueOrDefault(key);
        pending.Reductions[key] = used + contracts;
        decimal totalOpening = used + contracts - Math.Abs(held);
        if (used == 0m || totalOpening <= 0m) { return null; }
        if (TradingState == TradingState.Reducing || order.IsReduceOnly) { return "LIST_REDUCTION_EXCEEDS_POSITION"; }
        if (command.PositionId is null && ResolveOrderOms?.Invoke(order.StrategyId, command.ClientId, instrument.Id.Venue) == OmsType.Hedging)
        {
            return null;
        }

        pending.Reversal = new ReversingLeg(Math.Min(contracts, totalOpening), totalOpening, used <= Math.Abs(held));
        return null;
    }

    private void HandleModifyOrder(ModifyOrder command)
    {
        if (_config.Bypass)
        {
            Forward(command);
            return;
        }

        Order? order = _cache.Order(command.ClientOrderId);
        if (order is null)
        {
            DeniedCount++;
            // There is no cached order for the coordinator to update. Reply to the requesting strategy directly.
            _bus.Publish(Topics.OrderEvents(command.StrategyId), new OrderModifyRejected(command.ModuleHostId, command.StrategyId,
                command.MarketKey, command.ClientOrderId, command.VenueOrderId, null, "order not found",
                Guid.NewGuid(), Clock.Timestamp, Clock.Timestamp));
            return;
        }

        if (order.IsClosed)
        {
            RejectModify(order, "order already closed");
            return;
        }

        if (order.IsPending)
        {
            RejectModify(order, $"order already {order.Status}");
            return;
        }

        bool amendedInQuote = !order.QuantityInBase;
        if (!amendedInQuote && command.Quantity is { } amendedSize && amendedSize.Value < order.FilledQuantity.Value)
        {
            RejectModify(order, "Amended quantity is less than the quantity already filled");
            return;
        }

        Instrument? instrument = _cache.Instrument(order.MarketKey);
        if (instrument is not null)
        {
            if (command.Quantity is { } quantity)
            {
                string? qtyReason = amendedInQuote ? CheckQuoteQuantity(instrument, quantity) : CheckQuantity(instrument, quantity);
                if (qtyReason is not null)
                {
                    RejectModify(order, qtyReason);
                    return;
                }
            }

            if (command.Price is { } price)
            {
                string? pxReason = CheckPrice(instrument, price);
                if (pxReason is not null)
                {
                    RejectModify(order, pxReason);
                    return;
                }
            }

            if (command.TriggerPrice is { } trigger)
            {
                string? trReason = CheckTriggerPrice(instrument, order, trigger);
                if (trReason is not null)
                {
                    RejectModify(order, trReason);
                    return;
                }
            }

            if (instrument.MinNotional is not null || instrument.MaxNotional is not null ||
                (!order.IsReduceOnly && _config.MaxNotionalPerOrder.ContainsKey(order.MarketKey)))
            {
                Quantity amended = command.Quantity ?? order.Quantity;
                Price? reference = command.Price ?? order.Price ?? ReferencePrice(order, command.TriggerPrice);
                Money? notional = Cost(instrument, amended, reference, amendedInQuote);
                if (notional is null)
                {
                    RejectModify(order, "NOTIONAL_UNAVAILABLE");
                    return;
                }

                Money bounds = instrument.IsInverse && !amendedInQuote
                    ? instrument.NotionalValue(amended, Price.Zero(0), useQuoteForInverse: true) : notional.Value;
                if (instrument.MinNotional is { } min && bounds.Currency == min.Currency && bounds.Amount < min.Amount &&
                    !(order.IsReduceOnly && WouldReduce(order, command.ClientId)))
                {
                    RejectModify(order, $"NOTIONAL_LESS_THAN_MIN: {bounds} < {min}");
                    return;
                }
                if (instrument.MaxNotional is { } max && bounds.Currency == max.Currency && bounds.Amount > max.Amount)
                {
                    RejectModify(order, $"NOTIONAL_EXCEEDS_MAX: {bounds} > {max}");
                    return;
                }
                if (!order.IsReduceOnly && _config.MaxNotionalPerOrder.TryGetValue(order.MarketKey, out decimal cap) && notional.Value.Amount > cap)
                {
                    RejectModify(order, string.Create(CultureInfo.InvariantCulture, $"NOTIONAL_EXCEEDS_MAX_PER_ORDER: {notional} > {cap}"));
                    return;
                }
            }
        }

        if (instrument is null)
        {
            RejectModify(order, "Cannot verify a modification without the instrument");
            return;
        }

        if (CheckAmendment(instrument, order, command) is { } denied)
        {
            RejectModify(order, denied);
            return;
        }

        if (!CheckRate(_modifyTimes, _config.MaxOrderModifyRate))
        {
            RejectModify(order, $"Exceeded max order modify rate of {_config.MaxOrderModifyRate} per {_config.OrderRateInterval}");
            return;
        }

        Forward(command);
    }

    private string? CheckTriggerPrice(Instrument instrument, Order order, Price price)
    {
        if (order.TriggerMarketKey is not { } triggerMarket || triggerMarket == instrument.Id) { return CheckPrice(instrument, price); }
        return _cache.Instrument(triggerMarket) is { } reference ? CheckPrice(reference, price) : $"Unknown trigger market {triggerMarket}.";
    }

    private string? CheckAmendment(Instrument instrument, Order working, ModifyOrder command)
    {
        bool quote = !working.QuantityInBase;
        Quantity total = command.Quantity ?? working.Quantity;
        Price? previous = ReferencePrice(working);
        Price? proposed = command.Price ?? working.Price ?? ReferencePrice(working, command.TriggerPrice);
        bool greaterCost = proposed is { } next && previous is { } prior &&
            (instrument.IsInverse || quote ? next.Value < prior.Value : next.Value > prior.Value);
        if (total.Value <= working.Quantity.Value && !greaterCost) { return null; }
        if (TradingState == TradingState.Halted) { return "TRADING_HALTED"; }

        // Check the remaining instruction without changing the order that is
        // still working at the venue. Previously filled units are in the book.
        decimal remaining = working.LeavesQuantity.Value + (total.Value - working.Quantity.Value);
        if (remaining <= 0m) { return null; }
        var options = new Dictionary<string, string>(working.InitEvent.Options, StringComparer.Ordinal);
        if ((command.Price ?? working.Price) is { } limit) { options[Order.OptionKeys.Price] = limit.ToString(); }
        if ((command.TriggerPrice ?? working.TriggerPrice) is { } trigger) { options[Order.OptionKeys.TriggerPrice] = trigger.ToString(); }
        Order replacement = OrderUnpacker.FromInitialized(working.InitEvent with
        {
            Quantity = Quantity.FromDecimal(remaining), QuoteQuantity = quote, Options = options,
        });

        if (TradingState == TradingState.Reducing || working.IsReduceOnly)
        {
            decimal held = Holding(instrument, command.ClientId);
            if (!Opposes(working, held) || !FitsPosition(instrument, replacement, Math.Abs(held)))
            {
                return "TRADING_REDUCING: amendment exceeds closing inventory";
            }
        }

        return TrimToMaxPosition(instrument, replacement, command.ClientId)
            ?? CheckOrder(instrument, replacement, clientId: command.ClientId)
            ?? CheckLimits(instrument, replacement, clientId: command.ClientId)
            ?? CheckCaps(instrument, replacement, clientId: command.ClientId);
    }

    private string? CheckOrder(Instrument instrument, Order order, Pending? pending = null, PositionId? target = null, ClientId? clientId = null, bool scheduledParent = false)
    {
        // A quote-quantity order states its size in the quote currency: 1,000 means 1,000 USDT, not 1,000 BTC. Judging
        // it against the instrument's size rules, or costing it as a size times a price, said a 1,000 USDT buy needed
        // fifty million USDT.
        // Permit an actual reduce-only exit below the opening notional floor.
        // The flag alone must not exempt a new position, a reversal or an unrelated leg.
        if (order.DisplayQuantity is { } displayed && (displayed.IsZero || displayed.Value > order.Quantity.Value ||
            (!order.IsQuoteQuantity && (displayed.Precision > instrument.SizePrecision || displayed.Value % instrument.SizeIncrement.Value != 0m))))
        {
            return "INVALID_DISPLAY_QUANTITY";
        }
        Price? activation = order switch
        {
            TrailingStopMarketOrder trailing => trailing.ActivationPrice,
            TrailingStopLimitOrder trailing => trailing.ActivationPrice,
            _ => null,
        };
        if (activation is { } threshold && CheckTriggerPrice(instrument, order, threshold) is { } activationReason)
        {
            return activationReason;
        }
        bool close = order.IsReduceOnly && (target is { } id
            ? _cache.Position(id) is { IsOpen: true } position && position.MarketKey == order.MarketKey
                && position.StrategyId == order.StrategyId && position.IsOppositeSide(order.Side)
                && FitsPosition(instrument, order, position.Quantity.Value)
            : WouldReduce(order, clientId));
        // The schedule receives the parent. Every actual submission goes through the full
        // venue checks below. Account limits still apply to the full parent commitment.
        string? qty = order.IsQuoteQuantity ? CheckQuoteQuantity(instrument, order.Quantity, close, scheduledParent) : CheckQuantity(instrument, order.Quantity, scheduledParent);
        if (qty is not null)
        {
            return qty;
        }

        if (order.Price is { } price)
        {
            string? px = CheckPrice(instrument, price);
            if (px is not null)
            {
                return px;
            }
        }

        if (order.TriggerPrice is { } trigger)
        {
            string? tp = CheckTriggerPrice(instrument, order, trigger);
            if (tp is not null)
            {
                return tp;
            }
        }

        if (instrument.IsInverse && !order.IsQuoteQuantity)
        {
            Money face = instrument.NotionalValue(order.Quantity, Price.Zero(0), useQuoteForInverse: true);
            if (!close && instrument.MinNotional is { } min && min.Currency == face.Currency && face.Amount < min.Amount)
            {
                return $"NOTIONAL_LESS_THAN_MIN: {face} < {min}";
            }

            if (!scheduledParent && instrument.MaxNotional is { } max && max.Currency == face.Currency && face.Amount > max.Amount)
            {
                return $"NOTIONAL_EXCEEDS_MAX: {face} > {max}";
            }
        }

        if (_config.CheckCashBalance && order.IsSell && instrument is Equity &&
            AccountFor(instrument.Id.Venue, clientId) is CashAccount { Securities: { } holdings })
        {
            // A present snapshot is complete. An omitted symbol has no shares.
            decimal free = holdings.GetValueOrDefault(instrument.Id)?.Free ?? 0m;
            decimal required = order.Quantity.Value;
            if (order.IsQuoteQuantity)
            {
                if (ReferencePrice(order) is not { Value: > 0m } reference) { return "INSUFFICIENT_SHARES: price unavailable"; }
                required /= reference.Value * instrument.Multiplier.Value;
            }
            if (pending is { SharedExitInventory: false })
            {
                required += pending.Shares.GetValueOrDefault(instrument.Id);
                pending.Shares[instrument.Id] = required;
            }
            if (required > free) { return $"INSUFFICIENT_SHARES: {required} required, {free} free"; }
        }

        if (!order.IsQuoteQuantity && order.IsSell && !order.IsReduceOnly && _config.CheckCashBalance &&
            instrument is CurrencyPair && ReferencePrice(order) is null && instrument.BaseCurrency is { } asset &&
            AccountFor(order.MarketKey.Venue, clientId) is CashAccount seller)
        {
            Money required = seller.CalculateBalanceLocked(instrument, order.Side, order.Quantity, Price.Zero(instrument.PricePrecision));
            required = pending?.Reserve(order.MarketKey.Venue, required) ?? required;
            Money free = seller.BalanceFree(asset) ?? Money.Zero(asset);
            if (free.Amount < required.Amount) { return $"INSUFFICIENT_BALANCE: {required} required, {free} free"; }
        }

        if (Notional(instrument, order) is { } notional)
        {
            if (!scheduledParent && instrument.MaxNotional is { } maxNotional && notional.Currency.Equals(maxNotional.Currency) && notional.Amount > maxNotional.Amount)
            {
                return $"NOTIONAL_EXCEEDS_MAX: {notional} > {maxNotional}";
            }

            if (!close && instrument.MinNotional is { } minNotional && notional.Currency.Equals(minNotional.Currency) && notional.Amount < minNotional.Amount)
            {
                return $"NOTIONAL_LESS_THAN_MIN: {notional} < {minNotional}";
            }

            if (!order.IsReduceOnly && _config.MaxNotionalPerOrder.TryGetValue(order.MarketKey, out decimal maxPerOrder) && notional.Amount > maxPerOrder)
            {
                return string.Create(CultureInfo.InvariantCulture, $"NOTIONAL_EXCEEDS_MAX_PER_ORDER: {notional} > {maxPerOrder}");
            }

            Price? reference = ReferencePrice(order);
            if (order.IsQuoteQuantity && (instrument.Multiplier.IsZero || reference is { Value: <= 0m }))
            {
                return "INVALID_QUOTE_CONVERSION: a positive price and multiplier are required";
            }

            Quantity Contracts(Price price) => order.IsQuoteQuantity
                ? instrument.MakeQuantity(order.Quantity.Value / (instrument.Multiplier.Value * (instrument.IsInverse ? 1m : price.Value)))
                : order.Quantity;
            if (_config.CheckCashBalance && AccountFor(order.MarketKey.Venue, clientId) is CashAccount cash && !order.IsReduceOnly)
            {
                // A quote-quantity buy costs exactly the amount it names; a sell of that much quote currency has to
                // deliver the base it converts to at the reference price.
                Money required;
                if (order.IsQuoteQuantity && order.IsBuy)
                {
                    required = notional;
                }
                else if (reference is { } cashPrice)
                {
                    Quantity size = Contracts(cashPrice);
                    required = cash.CalculateBalanceLocked(instrument, order.Side, size, cashPrice);
                }
                else
                {
                    return null;
                }

                if (pending is { SharedExitInventory: false })
                {
                    required = pending.Reserve(order.MarketKey.Venue, required);
                }

                Money free = cash.BalanceFree(required.Currency) ?? Money.Zero(required.Currency);
                if (free.Amount < required.Amount)
                {
                    return $"INSUFFICIENT_BALANCE: {required} required, {free} free";
                }
            }

            // The same question on a margin account: not what the order costs, but what has to be posted to hold it.
            // The venue reports the margin already committed as the locked part of the balance, so what is free is
            // free of it, and an order that needs more than that is one the account cannot carry. Anything that
            // reduces is let through, because closing a position gives margin back rather than asking for more.
            bool hedgeOpening = target is null && ResolveOrderOms?.Invoke(order.StrategyId, clientId, instrument.Id.Venue) == OmsType.Hedging;
            if (_config.CheckMargin && reference is { } refPx && AccountFor(order.MarketKey.Venue, clientId) is MarginAccount marginAccount
                && !order.IsReduceOnly)
            {
                Quantity size = Contracts(refPx);
                Money required = AdditionalMargin(marginAccount, instrument, order, size, refPx, pending, hedgeOpening);
                required = pending?.Reserve(order.MarketKey.Venue, required) ?? required;
                Money free = marginAccount.BalanceFree(required.Currency) ?? Money.Zero(required.Currency);
                if (free.Amount < required.Amount)
                {
                    MarginDeniedCount++;
                    return string.Create(
                        CultureInfo.InvariantCulture,
                        $"INSUFFICIENT_MARGIN: {required} needed at {marginAccount.Leverage(instrument.Id)}x leverage, {free} free");
                }
            }
        }

        else if ((instrument.IsInverse || (scheduledParent && !order.IsReduceOnly)) && _config.MaxNotionalPerOrder.ContainsKey(instrument.Id))
        {
            return "NOTIONAL_UNAVAILABLE";
        }
        else if (instrument.IsInverse && (_limits.MaxExposure is not null
            || (_config.CheckMargin && AccountFor(instrument.Id.Venue, clientId) is MarginAccount)))
        {
            return "NOTIONAL_UNAVAILABLE";
        }

        return null;
    }

    private Money AdditionalMargin(MarginAccount account, Instrument instrument, Order order, Quantity size, Price price, Pending? pending, bool hedgeOpening)
    {
        decimal net = BookedPosition(instrument.Id, account);
        if (!hedgeOpening && Opposes(order, net))
        {
            // Every executable order can consume the closing inventory only once.
            // Exclude the order being amended. Cancellation releases the reservation.
            var key = (instrument.Id, order.Side);
            decimal claimed = pending?.MarginReductions.GetValueOrDefault(key) ?? 0m;
            foreach (Order working in WorkingOrders())
            {
                if (working.MarketKey != instrument.Id || working.Side != order.Side ||
                    working.ClientOrderId == order.ClientOrderId || (working.AccountId is { } owner && owner != account.Id)) { continue; }
                if (working.QuantityInBase) { claimed += working.LeavesQuantity.Value; }
                else if (ReferencePrice(working) is { Value: > 0m } workingPrice)
                {
                    claimed += working.LeavesQuantity.Value / (instrument.Multiplier.Value * (instrument.IsInverse ? 1m : workingPrice.Value));
                }
                else { claimed = Math.Abs(net); break; }
            }
            decimal offset = Math.Min(size.Value, Math.Max(0m, Math.Abs(net) - claimed));
            if (pending is not null)
            {
                pending.MarginReductions[key] = pending.MarginReductions.GetValueOrDefault(key) + offset;
            }
            if (size.Value == offset) { return Money.Zero(instrument.CostCurrency); }
            size = Quantity.FromDecimal(size.Value - offset);
        }

        if (account.MarginModel is TieredMarginModel)
        {
            var key = (instrument.Id, order.Side);
            var (held, basis) = pending?.MarginBasis.GetValueOrDefault(key) ?? default;
            if (held == 0m)
            {
                foreach (Position position in _cache.PositionsOpen(marketKey: instrument.Id)
                    .Where(p => p.AccountId == account.Id && !p.IsOppositeSide(order.Side)))
                {
                    held += position.Quantity.Value;
                    basis += position.Quantity.Value * (instrument.IsInverse ? 1m / position.AvgPxOpen : position.AvgPxOpen);
                }
            }

            Money Requirement(decimal quantity, decimal value) => account.CalculateInitialMargin(instrument,
                new Quantity(quantity, Math.Max(instrument.SizePrecision, size.Precision)), Price.FromDecimal(instrument.IsInverse ? quantity / value : value / quantity));
            decimal combined = held + size.Value;
            decimal totalBasis = basis + size.Value * (instrument.IsInverse ? 1m / price.Value : price.Value);
            if (pending is not null)
            {
                pending.MarginBasis[key] = (combined, totalBasis);
            }

            if (held > 0m && combined > 0m)
            {
                return Requirement(combined, totalBasis) - Requirement(held, basis);
            }
        }

        return account.CalculateInitialMargin(instrument, size, price);
    }

    /// <summary>What can be checked about an amount of quote currency: that it is there, and that it is not absurd.</summary>
    private static string? CheckQuoteQuantity(Instrument instrument, Quantity quantity, bool close = false, bool scheduledParent = false)
    {
        if (quantity.IsZero)
        {
            return "QUANTITY_ZERO";
        }

        if (!scheduledParent && instrument.MaxNotional is { } max && max.Currency.Equals(instrument.QuoteCurrency) && quantity.Value > max.Amount)
        {
            return $"NOTIONAL_EXCEEDS_MAX: {quantity} > {max}";
        }

        if (!close && instrument.MinNotional is { } min && min.Currency.Equals(instrument.QuoteCurrency) && quantity.Value < min.Amount)
        {
            return $"NOTIONAL_LESS_THAN_MIN: {quantity} < {min}";
        }

        return null;
    }

    private static string? CheckQuantity(Instrument instrument, Quantity quantity, bool scheduledParent = false)
    {
        if (quantity.Precision > instrument.SizePrecision)
        {
            return $"QUANTITY_PRECISION: {quantity.Precision} > instrument size precision {instrument.SizePrecision}";
        }

        if (instrument.SizeIncrement.Value > 0m && quantity.Value % instrument.SizeIncrement.Value != 0m)
        {
            return $"QUANTITY_INCREMENT: {quantity} is not a multiple of the size step {instrument.SizeIncrement}";
        }

        if (quantity.IsZero)
        {
            return "QUANTITY_ZERO";
        }

        if (!scheduledParent && instrument.MaxQuantity is { } max && quantity > max)
        {
            return $"QUANTITY_EXCEEDS_MAX: {quantity} > {max}";
        }

        if (instrument.MinQuantity is { } min && quantity < min)
        {
            return $"QUANTITY_LESS_THAN_MIN: {quantity} < {min}";
        }

        return null;
    }

    private static string? CheckPrice(Instrument instrument, Price price)
    {
        if (price.Precision > instrument.PricePrecision)
        {
            return $"PRICE_PRECISION: {price.Precision} > instrument price precision {instrument.PricePrecision}";
        }

        if (instrument.PriceIncrement.Value > 0m && price.Value % instrument.PriceIncrement.Value != 0m)
        {
            return $"PRICE_INCREMENT: {price} is not a multiple of the tick {instrument.PriceIncrement}";
        }

        if (!price.IsPositive)
        {
            return "PRICE_NOT_POSITIVE";
        }

        if (instrument.MaxPrice is { } max && price > max)
        {
            return $"PRICE_EXCEEDS_MAX: {price} > {max}";
        }

        if (instrument.MinPrice is { } min && price < min)
        {
            return $"PRICE_LESS_THAN_MIN: {price} < {min}";
        }

        return null;
    }

    /// <summary>
    /// The caps on how much the account may have going at once: open positions and working orders, per instrument and
    /// in total, counted from the cache. Like the limits, they only ever stop something being added - an order that
    /// reduces is not what runs a venue's book up - and they name the cap that stopped it. Returns the reason the
    /// order cannot be sent, or null.
    /// </summary>
    private string? CheckCaps(Instrument instrument, Order order, Pending? pending = null, ClientId? clientId = null)
    {
        if (_limits.MaxOpenPositionsPerInstrument is null && _limits.MaxOpenPositions is null
            && _limits.MaxWorkingOrdersPerInstrument is null && _limits.MaxWorkingOrders is null)
        {
            return null;
        }

        if (order.IsReduceOnly || (pending?.Reversal is null && WouldReduce(order, clientId)))
        {
            return null;
        }

        int here = _cache.PositionsOpenCount(marketKey: instrument.Id);
        if (_limits.MaxOpenPositionsPerInstrument is { } perInstrument && here >= perInstrument)
        {
            CapDeniedCount++;
            return $"POSITION_CAP: {here} open on {instrument.Id} reaches the cap of {perInstrument}";
        }

        // Adding to a position the account already holds opens nothing new, so only an instrument it is flat on can
        // take the total past its cap.
        var workingOrders = WorkingOrders().Where(o => o.ClientOrderId != order.ClientOrderId).ToList();
        var reservedMarkets = workingOrders.Where(o => !o.IsReduceOnly && _cache.PositionsOpenCount(marketKey: o.MarketKey) == 0)
            .Select(o => o.MarketKey).ToHashSet();
        if (pending is not null) { reservedMarkets.UnionWith(pending.NewMarkets); }
        int positions = _cache.PositionsOpen().Select(p => p.MarketKey).Union(reservedMarkets).Count();
        if (_limits.MaxOpenPositions is { } total && here == 0 && !reservedMarkets.Contains(instrument.Id) && positions >= total)
        {
            CapDeniedCount++;
            return $"POSITION_CAP: {positions} open across the account reaches the cap of {total}";
        }

        // Pending update/cancel orders are also indexed as open. Only count
        // submitted orders in addition to the open set.
        int working = workingOrders.Count(o => o.MarketKey == instrument.Id) + (pending?.Orders(instrument.Id) ?? 0);
        if (_limits.MaxWorkingOrdersPerInstrument is { } ordersHere && working >= ordersHere)
        {
            CapDeniedCount++;
            return $"ORDER_CAP: {working} working on {instrument.Id} reaches the cap of {ordersHere}";
        }

        int workingAll = workingOrders.Count + (pending?.Count ?? 0);
        if (_limits.MaxWorkingOrders is { } ordersAll && workingAll >= ordersAll)
        {
            CapDeniedCount++;
            return $"ORDER_CAP: {workingAll} working across the account reaches the cap of {ordersAll}";
        }

        return null;
    }

    /// <summary>
    /// What the orders already judged in one submitted list would add if they all went: an order list is judged order
    /// by order, and a list nobody counted could walk past a limit or a cap one small order at a time.
    /// </summary>
    private IEnumerable<Order> WorkingOrders() => _cache.OrdersOpen()
        .Concat(_cache.OrdersInflight().Where(o => o.Status == OrderStatus.Submitted))
        .Concat(_cache.OrdersEmulated());

    private decimal WorkingExposure(Venue venue, Currency currency, ClientOrderId replacing)
    {
        decimal exposure = 0m;
        foreach (Order order in WorkingOrders())
        {
            if (order.ClientOrderId == replacing || order.MarketKey.Venue != venue || order.IsReduceOnly || WouldReduce(order) ||
                _cache.Instrument(order.MarketKey) is not { } instrument) { continue; }
            Money? value = Cost(instrument, order.LeavesQuantity, ReferencePrice(order), !order.QuantityInBase);
            if (value is { } reserved && reserved.Currency == currency) { exposure += reserved.Amount; }
        }
        return exposure;
    }

    private readonly record struct ReversingLeg(decimal Opening, decimal TotalOpening, bool FirstCrossing);

    private sealed class Pending
    {
        public bool SharedExitInventory { get; init; }
        public Dictionary<(MarketKey, OrderSide), decimal> Reductions { get; } = new();
        public Dictionary<(MarketKey, OrderSide), decimal> PositionBase { get; } = new();
        public Dictionary<MarketKey, decimal> Shares { get; } = new();
        public Dictionary<(MarketKey, OrderSide), decimal> MarginReductions { get; } = new();
        public ReversingLeg? Reversal { get; set; }

        private readonly Dictionary<(Venue, Currency), decimal> _reserved = new();
        private readonly Dictionary<Currency, decimal> _exposure = new();
        private readonly Dictionary<MarketKey, int> _orders = new();

        public int Count { get; private set; }
        public HashSet<MarketKey> NewMarkets { get; } = new();
        public Dictionary<(MarketKey, OrderSide), (decimal Quantity, decimal Basis)> MarginBasis { get; } = new();

        public Money Reserve(Venue venue, Money required)
        {
            var key = (venue, required.Currency);
            decimal total = _reserved.GetValueOrDefault(key) + required.Amount;
            _reserved[key] = total;
            return new Money(total, required.Currency);
        }

        public decimal Exposure(Currency currency) => _exposure.GetValueOrDefault(currency);

        public int Orders(MarketKey marketKey) => _orders.GetValueOrDefault(marketKey);

        public void Add(MarketKey marketKey, Money? notional, bool newMarket)
        {
            if (newMarket)
            {
                NewMarkets.Add(marketKey);
            }

            _orders[marketKey] = _orders.GetValueOrDefault(marketKey) + 1;
            Count++;
            if (notional is { } money)
            {
                _exposure[money.Currency] = _exposure.GetValueOrDefault(money.Currency) + money.Amount;
            }
        }
    }

    /// <summary>The price an order's value is judged against: its own, its trigger, or what the market last said.</summary>
    private Price? ReferencePrice(Order order, Price? amendedTrigger = null) =>
        order.Price ?? (order.TriggerMarketKey is null || order.TriggerMarketKey == order.MarketKey ? amendedTrigger ?? order.TriggerPrice : null)
        ?? _cache.Price(order.MarketKey, order.IsBuy ? PriceType.Ask : PriceType.Bid) ?? _cache.Price(order.MarketKey, PriceType.Last);

    private static Money? Cost(Instrument instrument, Quantity quantity, Price? reference, bool quote)
    {
        if (instrument.IsInverse && reference is not { Value: > 0m })
        {
            return null;
        }

        if (quote)
        {
            decimal amount = instrument.IsInverse ? quantity.Value / reference!.Value.Value : quantity.Value;
            return new Money(amount, instrument.CostCurrency);
        }

        return reference is { } px ? instrument.NotionalValue(quantity, px) : null;
    }

    private Money? Notional(Instrument instrument, Order order) =>
        Cost(instrument, order.Quantity, ReferencePrice(order), order.IsQuoteQuantity);

    private Money? ExposureChange(Instrument instrument, Order order, Pending? pending)
    {
        Money? notional = Notional(instrument, order);
        if (pending?.Reversal is { } reversal && ReferencePrice(order) is { } reference)
        {
            Money opening = instrument.NotionalValue(Quantity.FromDecimal(reversal.Opening), reference);
            decimal replaced = reversal.FirstCrossing ? _portfolio.NetExposure(instrument.Id)?.Amount ?? 0m : 0m;
            return new Money(opening.Amount - replaced, opening.Currency);
        }
        decimal held = _portfolio.NetPosition(instrument.Id);
        if (notional is not { } value || !Opposes(order, held) || pending?.Orders(instrument.Id) > 0 ||
            ReferencePrice(order) is not { } px)
        {
            return notional;
        }

        Money closed = instrument.NotionalValue(new Quantity(Math.Abs(held), instrument.SizePrecision), px);
        decimal remaining = Math.Abs(value.Amount - closed.Amount);
        decimal carried = _portfolio.NetExposure(instrument.Id)?.Amount ?? 0m;
        return new Money(remaining - carried, value.Currency);
    }

    /// <summary>What the open-loss watch listens to: everything that changes what an open position is worth.</summary>
    private static readonly string[] WatchedTopics = [Topics.AllQuotes, Topics.AllTrades, Topics.AllBars, Topics.AllMarkPrices];

    /// <summary>
    /// A price arrived. The watch runs at most once per <see cref="OrderPolicyConfig.LossWatchInterval"/> of the
    /// engine's own clock, which is simulated time in a backtest, so a run watches the same moments every time.
    /// </summary>
    internal override void DisposeOwnedState()
    {
        foreach (string topic in WatchedTopics)
        {
            _bus.Unsubscribe(topic, OnPriceSeen);
        }
    }

    private void OnPriceSeen(object message)
    {
        if (!_config.Bypass && _startedPeriod is not null && _observedPeriod != PeriodOf(Clock.Timestamp))
        {
            _observedPeriod = PeriodOf(Clock.Timestamp);
            foreach (Venue venue in WatchedVenues()) { MarkFor(venue); }
        }

        if (_config.Bypass || TradingState != TradingState.Active || (_limits.MaxLossPerPeriod is null && _limits.MaxDrawdown is null))
        {
            return;
        }

        UnixNanos now = Clock.Timestamp;
        if (_lastWatch is { } last && now - last < _config.LossWatchInterval)
        {
            return;
        }

        _lastWatch = now;
        WatchOpenLoss();
    }

    /// <summary>
    /// Reviews what the account is down at this moment - what the period has realised and what its open positions are
    /// worth - and stops the engine trading when a loss limit has been reached. Judging orders alone could not see a
    /// position moving against a node between one fill and the next, which is when the damage is done: a strategy that
    /// holds through a fall and sends nothing is invisible to a check that only runs on what it sends. A host may call
    /// this itself; nothing goes wrong if it is called more often than the interval, which only paces the prices.
    /// </summary>
    public void WatchOpenLoss()
    {
        LossWatchCount++;
        if (_config.Bypass || TradingState != TradingState.Active || (_limits.MaxLossPerPeriod is null && _limits.MaxDrawdown is null))
        {
            return;
        }

        foreach (Venue venue in WatchedVenues())
        {
            PeriodMark mark = MarkFor(venue);
            foreach (Currency currency in LossCurrencies(venue))
            {
                if (_limits.MaxLossPerPeriod is { } limit && limit.In(currency, mark.Equity(currency)) is { } allowed)
                {
                    decimal lost = LostThisPeriod(venue, currency, mark);
                    if (lost >= allowed.Amount)
                    {
                        StopTrading($"LOSS_LIMIT: {new Money(lost, currency)} lost this period, realised and open, reaches the limit of {allowed}");
                        return;
                    }
                }

                if (DrawdownBreach(venue, currency, mark) is not null)
                {
                    return;
                }
            }
        }
    }

    /// <summary>The currencies a venue has anything to lose in: what it has realised, and what its open positions are in.</summary>
    private IEnumerable<Venue> WatchedVenues() => _cache.Accounts().Select(a => a.Id.Venue)
        .Concat(_cache.PositionsOpen().Select(p => p.MarketKey.Venue)).Distinct();

    private IEnumerable<Currency> LossCurrencies(Venue venue) =>
        _portfolio.RealizedPnls(venue).Keys.Union(_portfolio.UnrealizedPnls(venue).Keys);

    /// <summary>
    /// What the period has lost in one currency at this moment: how far realised and open profit together have fallen
    /// since the period opened. A loss is positive, which is how the limits read.
    /// </summary>
    private decimal LostThisPeriod(Venue venue, Currency currency, PeriodMark mark) =>
        mark.Realized(currency) + mark.Unrealized(currency)
        - Amount(_portfolio.RealizedPnls(venue), currency)
        - Amount(_portfolio.UnrealizedPnls(venue), currency);

    /// <summary>
    /// What the engine does to itself when a loss limit is reached, if it was told to do anything: it stops trading
    /// and stays stopped. Reducing, not halted - nothing that would add gets through, and everything that gets a
    /// position out still does. A host resumes it, and a new period does not.
    /// <para>
    /// Once per period, and no more: a host that resumes a node it stopped is not overruled a second later by the
    /// same loss. What it gets back is the rest of the period judged order by order - the limit still denies what
    /// would add while the loss stands - so a host that means to trade past the limit raises or clears the limit.
    /// </para>
    /// </summary>
    private void StopTrading(string reason)
    {
        long period = PeriodOf(Clock.Timestamp);
        if (_limits.OnLossLimit == LossLimitBreach.DenyAdds || TradingState != TradingState.Active || _stoppedPeriod == period)
        {
            return;
        }

        _stoppedPeriod = period;
        LossLimitStoppedCount++;
        LastLossStopReason = reason;
        Log.LogWarning("Trading stopped: {Reason}. Nothing that adds will be sent until a host resumes the node", reason);
        SetTradingState(TradingState.Reducing);

        if (_limits.OnLossLimit == LossLimitBreach.Flatten)
        {
            Flatten();
        }
    }

    public string? LastLossStopReason { get; private set; }

    /// <summary>
    /// Takes the book off the venue: every working order cancelled, every open position sent a reduce-only market
    /// order. Sent through this engine's own endpoint, the way a host's own flatten does, so the orders are judged
    /// like any other - they reduce, so the state this engine has just put itself into lets them through.
    /// </summary>
    internal IEnumerable<Order> OrdersForFlatten() => WorkingOrders().Concat(
        _cache.Orders().Where(order => order.Status == OrderStatus.Initialized && order.OrderScheduleId is not null && order.ExecSpawnId is null));

    internal bool SubmitShutdownClose(SubmitOrder command)
    {
        Order order = command.Order;
        if (!order.IsReduceOnly || command.PositionId is not { } target ||
            _cache.Position(target) is not { IsOpen: true } position || position.MarketKey != order.MarketKey ||
            position.StrategyId != order.StrategyId || !position.IsOppositeSide(order.Side) ||
            order.IsQuoteQuantity || order.Quantity.Value > position.Quantity.Value)
        {
            Deny(order, "INVALID_SHUTDOWN_CLOSE");
            return false;
        }
        CommandCount++;
        return HandleSubmitOrder(command, emergencyClose: true);
    }

    private void Flatten()
    {
        ModuleHostId moduleHostId = _bus.ModuleHostId;
        UnixNanos now = Clock.Timestamp;

        foreach (IGrouping<StrategyId, Order> byStrategy in OrdersForFlatten().GroupBy(o => o.StrategyId))
        {
            foreach (MarketKey marketKey in byStrategy.Select(o => o.MarketKey).Distinct().ToList())
            {
                _bus.Send(Endpoints.OrderPolicyExecute, new CancelAllOrders(moduleHostId, byStrategy.Key, marketKey, null, null, Guid.NewGuid(), now));
            }
        }

        foreach (IGrouping<StrategyId, Position> byStrategy in _cache.PositionsOpen().GroupBy(p => p.StrategyId))
        {
            // The same id seeding a host's own flatten uses: far enough past the strategy's own count that a closing
            // order cannot collide with one the strategy is about to write.
            StrategyId owner = byStrategy.Key;
            StrategyConfig? config = StrategySettings?.Invoke(owner);
            StrategyId idOwner = config?.OrderIdTag is { } tag ? new StrategyId($"{owner.Value.Split('-')[0]}-{tag}") : owner;
            OrderFactory factory = new(moduleHostId, owner, Clock, _cache.Orders(strategyId: owner).Count + 1000,
                useHyphens: config?.UseHyphensInClientOrderIds ?? true, idOwner: idOwner) { OwnershipCache = _cache };
            foreach (Position position in byStrategy.ToList())
            {
                MarketOrder order = factory.Market(position.MarketKey, position.Side.ClosingSide(), position.Quantity, reduceOnly: true, tags: ["LOSS_LIMIT_FLATTEN"]);
                _cache.AddOrder(order, position.Id);
                Log.LogWarning("Closing {Position} on {MarketKey}: {Side} {Quantity} reduce-only, because the loss limit was reached",
                    position.Id, position.MarketKey, order.Side, order.Quantity);
                // Only closes generated here bypass the ordinary submit burst limit.
                // A caller cannot opt into this path with an order tag.
                if (SubmitShutdownClose(new SubmitOrder(moduleHostId, byStrategy.Key, order, position.Id, null, null, Guid.NewGuid(), now)))
                {
                    LossLimitFlattenedCount++;
                }
            }
        }
    }

    /// <summary>
    /// The account-wide limits: what the period may lose and what the account may carry. Both are measured from the
    /// portfolio, in the currency the figure is denominated in, and both let through anything that reduces - a limit
    /// that stopped someone closing a losing position would turn a bad day into a worse one. Returns the reason the
    /// order cannot be sent, or null.
    /// </summary>
    private string? CheckLimits(Instrument instrument, Order order, Pending? pending = null, ClientId? clientId = null)
    {
        if (_limits.MaxLossPerPeriod is null && _limits.MaxDrawdown is null && _limits.MaxExposure is null)
        {
            return null;
        }

        if (order.IsReduceOnly || (pending?.Reversal is null && WouldReduce(order, clientId)))
        {
            return null;
        }

        Venue venue = order.MarketKey.Venue;
        PeriodMark mark = MarkFor(venue);

        foreach (Currency currency in LossCurrencies(venue).Append(instrument.SettlementCurrency).Distinct())
        {
            if (_limits.MaxLossPerPeriod is { } lossLimit && lossLimit.In(currency, mark.Equity(currency)) is { } allowed)
            {
                decimal lost = LostThisPeriod(venue, currency, mark);
                if (lost >= allowed.Amount)
                {
                    LossLimitDeniedCount++;
                    string reason = $"LOSS_LIMIT: {new Money(lost, currency)} lost this period, realised and open, reaches the limit of {allowed}";
                    StopTrading(reason);
                    return reason;
                }
            }
            if (DrawdownBreach(venue, currency, mark) is { } drawdown)
            {
                LossLimitDeniedCount++;
                return drawdown;
            }
        }

        if (_limits.MaxExposure is { } exposureLimit)
        {
            Currency currency = instrument.CostCurrency;
            if (exposureLimit.In(currency, mark.Equity(currency)) is { } allowed)
            {
                decimal carried = Amount(_portfolio.NetExposures(venue), currency) + WorkingExposure(venue, currency, order.ClientOrderId)
                    + (pending?.Exposure(currency) ?? 0m)
                    + (ExposureChange(instrument, order, pending) is { } notional && notional.Currency.Equals(currency) ? notional.Amount : 0m);
                if (carried > allowed.Amount)
                {
                    ExposureLimitDeniedCount++;
                    return $"EXPOSURE_LIMIT: {new Money(carried, currency)} carried with this order exceeds the limit of {allowed}";
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Which period a moment falls in. With no reset offset, periods are counted off the epoch, so a day is a UTC day.
    /// A reset of 08:00 UTC shifts that boundary without changing the length of the window.
    /// </summary>
    private long PeriodOf(UnixNanos ts)
    {
        Int128 span = (Int128)_limits.LossPeriod.Ticks * UnixNanos.NanosPerTick;
        if (span <= 0)
        {
            return 0;
        }

        Int128 shift = (Int128)Math.Max(0L, _limits.LossReset.Ticks) * UnixNanos.NanosPerTick % span;
        Int128 adjusted = ts.Value - shift;
        return (long)(adjusted / span - (adjusted % span < 0 ? 1 : 0));
    }

    /// <summary>
    /// A drawdown breach, or null. The close-positions switch is the same one daily loss uses.
    /// </summary>
    private string? DrawdownBreach(Venue venue, Currency currency, PeriodMark dayMark)
    {
        if (_limits.MaxDrawdown is not { } limit)
        {
            return null;
        }

        NoteHigh(venue, currency);
        decimal lost = _limits.DrawdownBaseline switch
        {
            DrawdownBaseline.SinceStart => LostThisPeriod(venue, currency, StartMark(venue)),
            DrawdownBaseline.SinceHigh => HighDrop(venue, currency),
            _ => LostThisPeriod(venue, currency, dayMark),
        };
        Money? equity = _limits.DrawdownBaseline switch
        {
            DrawdownBaseline.SinceStart => StartMark(venue).Equity(currency),
            DrawdownBaseline.SinceHigh => _high.TryGetValue((venue, currency), out Level peak) ? peak.Equity : dayMark.Equity(currency),
            _ => dayMark.Equity(currency),
        };
        if (limit.In(currency, equity) is not { } allowed || lost < allowed.Amount)
        {
            return null;
        }

        string reason = $"DRAWDOWN_LIMIT: {new Money(lost, currency)} down from {BaselineName()} reaches the limit of {allowed}";
        StopTrading(reason);
        return reason;
    }

    private string BaselineName() => _limits.DrawdownBaseline switch
    {
        DrawdownBaseline.SinceStart => "the start of the node",
        DrawdownBaseline.SinceHigh => "the high since the node started",
        _ => "the start of the day",
    };

    private PeriodMark StartMark(Venue venue) => _start.TryGetValue(venue, out PeriodMark? mark) ? mark : MarkFor(venue);

    private decimal HighDrop(Venue venue, Currency currency)
    {
        decimal realized = Amount(_portfolio.RealizedPnls(venue), currency);
        if (!_high.TryGetValue((venue, currency), out Level peak))
        {
            return 0m;
        }

        return peak.Pnl - (realized + Amount(_portfolio.UnrealizedPnls(venue), currency));
    }

    private void NoteHigh(Venue venue, Currency currency)
    {
        decimal realized = Amount(_portfolio.RealizedPnls(venue), currency);
        decimal pnl = realized + Amount(_portfolio.UnrealizedPnls(venue), currency);
        Money? equity = null;
        if (_cache.AccountForVenue(venue)?.Balances is { } balances)
        {
            foreach (KeyValuePair<Currency, AccountBalance> pair in balances)
            {
                if (pair.Key.Equals(currency))
                {
                    equity = AccountEquity(_cache.AccountForVenue(venue)!, currency, pair.Value.Total);
                    break;
                }
            }
        }

        var key = (venue, currency);
        if (!_high.TryGetValue(key, out Level peak))
        {
            PeriodMark opening = StartMark(venue);
            peak = new Level(opening.Realized(currency) + opening.Unrealized(currency), opening.Equity(currency));
            _high[key] = peak;
        }
        if (pnl > peak.Pnl)
        {
            _high[key] = new Level(pnl, equity);
        }
        else if (peak.Equity is null && equity is { } firstBalance)
        {
            _high[key] = new Level(peak.Pnl, new Money(firstBalance.Amount + peak.Pnl - pnl, currency));
        }
    }

    private readonly record struct Level(decimal Pnl, Money? Equity);

    /// <summary>
    /// Where the venue stood when the current period opened. A period that rolled while the engine was running is
    /// marked at where the account stands now. A venue the engine meets for the first time inside the period it began
    /// its own life in was not trading when it began, so that period opens at nothing realised - otherwise a loss
    /// taken before the first order of the run would be marked as the opening balance and never counted.
    /// </summary>
    private PeriodMark MarkFor(Venue venue, bool restored = false)
    {
        long period = PeriodOf(Clock.Timestamp);
        _startedPeriod ??= period;
        if (_marks.TryGetValue(venue, out PeriodMark? mark) && mark.Period == period)
        {
            mark.Observe(_cache.AccountForVenue(venue), this);
            return mark;
        }

        bool openedFlat = !restored && mark is null && period == _startedPeriod;
        mark = new PeriodMark(
            period,
            openedFlat ? EmptyMoney : _portfolio.RealizedPnls(venue),
            openedFlat ? EmptyMoney : _portfolio.UnrealizedPnls(venue));
        if (restored)
        {
            foreach (Position held in _cache.PositionsOpen(venue))
            {
                if (PositionPrice(held.MarketKey, held.IsLong) is null) { mark.AwaitOpeningPrice(held); }
            }
        }
        mark.Observe(_cache.AccountForVenue(venue), this);
        _marks[venue] = mark;
        _start.TryAdd(venue, mark);
        return mark;
    }

    private Price? PositionPrice(MarketKey market, bool isLong) =>
        _cache.Price(market, isLong ? PriceType.Bid : PriceType.Ask) ?? _cache.Price(market, PriceType.Last) ?? _cache.Price(market, PriceType.Mark);

    private Money AccountEquity(Account account, Currency currency, Money balance)
    {
        decimal amount = balance.Amount;
        if (account is MarginAccount)
        {
            amount += Amount(_portfolio.UnrealizedPnls(account.Id.Venue), currency);
        }
        else if (account is CashAccount)
        {
            foreach (var (asset, held) in account.Balances)
            {
                if (asset != currency && held.Total.Amount != 0m && _cache.ExchangeRate(asset, currency) is > 0m and { } rate)
                {
                    amount += held.Total.Amount * rate;
                }
            }
        }

        return new Money(amount, currency);
    }

    private static readonly IReadOnlyDictionary<Currency, Money> EmptyMoney = new Dictionary<Currency, Money>();

    private static decimal Amount(IReadOnlyDictionary<Currency, Money> figures, Currency currency) =>
        figures.TryGetValue(currency, out Money money) ? money.Amount : 0m;

    /// <summary>
    /// Where a venue stood when the current loss period opened: what it had realised, what its open positions were
    /// worth, and what the account was worth. A period that opens where the engine's own life began opens at nothing
    /// on both counts, so a loss taken inside the run is counted whether it was closed or is still open.
    /// </summary>
    private sealed class PeriodMark
    {
        private readonly IReadOnlyDictionary<Currency, Money> _realized;
        private readonly Dictionary<Currency, Money> _unrealized;
        private readonly List<(Position Position, decimal Entry, decimal Signed)> _unpricedPositions = [];
        private readonly Dictionary<(Currency Target, Currency Asset), decimal> _unpricedAssets = new();
        private readonly Dictionary<Currency, Money> _equity = new();

        public PeriodMark(
            long period,
            IReadOnlyDictionary<Currency, Money> realized,
            IReadOnlyDictionary<Currency, Money> unrealized)
        {
            Period = period;
            _realized = realized;
            _unrealized = new Dictionary<Currency, Money>(unrealized);
        }

        public void AwaitOpeningPrice(Position position) => _unpricedPositions.Add((position, position.AvgPxOpen, position.SignedQuantity));

        public void Observe(Account? account, OrderPolicy policy)
        {
            for (int i = _unpricedPositions.Count - 1; i >= 0; i--)
            {
                var (position, entry, signed) = _unpricedPositions[i];
                if (policy.PositionPrice(position.MarketKey, signed > 0m) is not { } price) { continue; }
                Money pnl = position.UnrealizedAt(entry, signed, price);
                _unrealized[pnl.Currency] = new Money(Unrealized(pnl.Currency) + pnl.Amount, pnl.Currency);
                _unpricedPositions.RemoveAt(i);
            }

            if (account is null)
            {
                return;
            }

            // An account and its individual currencies can arrive after the first order of the period.
            foreach ((Currency currency, AccountBalance balance) in account.Balances)
            {
                if (!_equity.ContainsKey(currency))
                {
                    _equity[currency] = policy.AccountEquity(account, currency, balance.Total);
                    if (account is CashAccount)
                    {
                        foreach (var (asset, held) in account.Balances)
                        {
                            if (asset != currency && !held.Total.IsZero && policy._cache.ExchangeRate(asset, currency) is not > 0m)
                            {
                                _unpricedAssets[(currency, asset)] = held.Total.Amount;
                            }
                        }
                    }
                }
            }

            foreach (var (pair, units) in _unpricedAssets.ToArray())
            {
                if (policy._cache.ExchangeRate(pair.Asset, pair.Target) is > 0m and { } rate)
                {
                    _equity[pair.Target] += new Money(units * rate, pair.Target);
                    _unpricedAssets.Remove(pair);
                }
            }
        }

        public long Period { get; }

        public decimal Realized(Currency currency) => _realized.TryGetValue(currency, out Money money) ? money.Amount : 0m;

        public decimal Unrealized(Currency currency) => _unrealized.TryGetValue(currency, out Money money) ? money.Amount : 0m;

        public Money? Equity(Currency currency) => _equity.TryGetValue(currency, out Money money) ? money : null;
    }

    /// <summary>
    /// Denies an adding order that would pass the launch limit for this instrument. Reducing orders are left alone.
    /// </summary>
    private string? TrimToMaxPosition(Instrument instrument, Order order, ClientId? clientId, Pending? pending = null)
    {
        if (order.IsReduceOnly || _limits.MaxPositionBase is null ||
            !_limits.MaxPositionBase.TryGetValue(order.MarketKey.Value, out decimal cap) || cap <= 0m)
        {
            return null;
        }

        decimal multiplier = instrument.Multiplier.Value;
        if (multiplier <= 0m) { return "MAX_POSITION: invalid contract multiplier"; }
        decimal price = 1m;
        if (instrument.IsInverse || order.IsQuoteQuantity)
        {
            if (ReferencePrice(order) is not { Value: > 0m } reference) { return "MAX_POSITION: base conversion needs a price"; }
            price = reference.Value;
        }

        // A cash wallet may already hold inventory from before this strategy opened.
        // Use the higher balance for additions without changing the safe exit quantity.
        decimal held = Holding(instrument, clientId, includeInventory: true);
        decimal unit = instrument.IsInverse ? multiplier / price : multiplier;
        decimal added = order.IsQuoteQuantity ? order.Quantity.Value / price : order.Quantity.Value * unit;
        if (unit <= 0m || added <= 0m) { return "MAX_POSITION: invalid base conversion"; }
        if (pending is { SharedExitInventory: false })
        {
            var key = (instrument.Id, order.Side);
            added += pending.PositionBase.GetValueOrDefault(key);
            pending.PositionBase[key] = added;
        }

        decimal existing = Math.Abs(held) * unit;
        // A netting reversal closes the old side before opening the other side.
        // Independent legs in opposite directions cannot guarantee one another's fills.
        decimal projected = Opposes(order, held) ? added - existing : existing + added;
        return projected <= cap ? null
            : $"MAX_POSITION: order {order.Quantity.Value} would exceed the cap of {cap} {instrument.BaseCurrency?.Code ?? "base"}";
    }

    /// <summary>
    /// Spot uses the account's base-asset balance, so coins that were already there are part of the position.
    /// A derivative uses the open position the portfolio is tracking.
    /// When cash is flat but the book still shows a strategy position (delayed balance / fee dust), keep the book size
    /// so Reducing closes are not denied while coins remain on the venue.
    /// </summary>
    private decimal Holding(Instrument instrument, ClientId? clientId = null, bool includeInventory = false)
    {
        var selected = AccountFor(instrument.Id.Venue, clientId);
        decimal portfolio = BookedPosition(instrument.Id, selected);
        if (instrument is CurrencyPair && instrument.BaseCurrency is { } baseCurrency
            && selected is CashAccount cash
            && cash.BalanceTotal(baseCurrency) is { } total)
        {
            decimal cashAmount = instrument.Multiplier.IsZero ? 0m : total.Amount / instrument.Multiplier.Value;
            if (cashAmount == 0m)
            {
                return portfolio;
            }
            if (portfolio == 0m)
            {
                return cashAmount;
            }
            if (Math.Sign(cashAmount) != Math.Sign(portfolio))
            {
                return cashAmount;
            }
            if (includeInventory)
            {
                return Math.Sign(cashAmount) * Math.Max(Math.Abs(cashAmount), Math.Abs(portfolio));
            }
            // Same side: never oversell the thinner of cash vs book (venue fees shrink cash first).
            return Math.Sign(cashAmount) * Math.Min(Math.Abs(cashAmount), Math.Abs(portfolio));
        }

        return portfolio;
    }

    private static bool Opposes(Order order, decimal holding) =>
        (holding > 0m && order.IsSell) || (holding < 0m && order.IsBuy);

    private bool FitsPosition(Instrument instrument, Order order, decimal quantity)
    {
        if (!order.IsQuoteQuantity)
        {
            return order.Quantity.Value <= quantity;
        }

        return !instrument.Multiplier.IsZero && ReferencePrice(order) is { Value: > 0m } price &&
            order.Quantity.Value <= quantity * instrument.Multiplier.Value * (instrument.IsInverse ? 1m : price.Value);
    }

    private string? CheckReduction(Instrument instrument, Order order, PositionId? target, ClientId? clientId)
    {
        if (order.IsReduceOnly && target is { } id && _cache.Position(id) is { IsOpen: true } position &&
            position.MarketKey == order.MarketKey && position.StrategyId == order.StrategyId &&
            position.IsOppositeSide(order.Side) && FitsPosition(instrument, order, position.Quantity.Value))
        {
            // A targeted exit uses that leg's inventory, including when another account is the venue default.
            return instrument is CurrencyPair && order.IsSell && _cache.Account(position.AccountId) is CashAccount cash
                ? TrimReducingQuantity(instrument, order, position.Quantity.Value, clientId, cash) : null;
        }

        if (TradingState == TradingState.Reducing)
        {
            if (order.IsReduceOnly && target is not null)
            {
                return "TRADING_REDUCING: order does not close the specified position";
            }
            return WouldReduce(order, clientId) ? TrimReducingQuantity(instrument, order, clientId: clientId)
                : "TRADING_REDUCING: order would not reduce a position";
        }

        // Active spot exits size from the fill book. Fees may already have reduced available cash.
        return instrument is CurrencyPair && !order.IsQuoteQuantity && WouldReduce(order, clientId)
            ? TrimReducingQuantity(instrument, order, clientId: clientId) : null;
    }

    private decimal BookedPosition(MarketKey marketKey, Account? account) => account is null
        ? _portfolio.NetPosition(marketKey)
        : _cache.PositionsOpen(marketKey: marketKey).Where(position => position.AccountId == account.Id).Sum(position => position.SignedQuantity);

    private bool WouldReduce(Order order, ClientId? clientId = null)
    {
        Instrument? instrument = _cache.Instrument(order.MarketKey);
        decimal net = instrument is null ? _portfolio.NetPosition(order.MarketKey) : Holding(instrument, clientId);
        if (!Opposes(order, net))
        {
            return false;
        }

        if (order.IsQuoteQuantity)
        {
            return instrument is not null && FitsPosition(instrument, order, Math.Abs(net));
        }

        // Reducing commands are trimmed to the actual holding. A spot sale
        // sized from the fill book can require the same trim for fees.
        return TradingState == TradingState.Reducing || order.Quantity.Value <= Math.Abs(net)
            || (instrument is CurrencyPair && order.Quantity.Value <= Math.Abs(BookedPosition(order.MarketKey, AccountFor(order.MarketKey.Venue, clientId))));
    }

    /// <summary>Shrinks a Reducing close to the held size (stepped). Returns a deny reason when nothing remains.</summary>
    private string? TrimReducingQuantity(Instrument instrument, Order order, decimal? targetQuantity = null, ClientId? clientId = null, CashAccount? owner = null)
    {
        if (order.IsQuoteQuantity)
        {
            // The converted amount was verified by WouldReduce. Trimming
            // quote currency against a base quantity would change its units.
            return null;
        }

        decimal booked = targetQuantity ?? Math.Abs(BookedPosition(order.MarketKey, AccountFor(order.MarketKey.Venue, clientId)));
        if (booked <= 0m)
        {
            booked = Math.Abs(Holding(instrument, clientId));
        }
        decimal cap = SpotSellable.Base(instrument, booked, order.IsSell ? CashBase(instrument, clientId, owner) : null);
        if (order.Quantity.Value <= cap)
        {
            return null;
        }
        if (cap <= 0m)
        {
            // Dust cash must not deny a close of a position the book still holds. That denial
            // left the position open after Stop and close all while a loss-limit flatten sold.
            if (booked > 0m)
            {
                return null;
            }
            return "TRADING_REDUCING: order would not reduce a position";
        }

        if (order.TrimQuantity(new Quantity(cap, instrument.SizePrecision)))
        {
            Log.LogInformation("Trimmed reducing {ClientOrderId} on {MarketKey} to {Quantity}", order.ClientOrderId, order.MarketKey, cap);
        }

        return null;
    }

    private decimal? CashBase(Instrument instrument, ClientId? clientId, CashAccount? owner = null) =>
        instrument.BaseCurrency is { } baseCurrency
        && (owner ?? AccountFor(instrument.Id.Venue, clientId)) is CashAccount cash
        && cash.BalanceTotal(baseCurrency) is { } total
            ? instrument.Multiplier.IsZero ? 0m : total.Amount / instrument.Multiplier.Value
            : null;


    private bool CheckRate(Queue<UnixNanos> times, int max)
    {
        UnixNanos now = Clock.Timestamp;
        UnixNanos cutoff = now - _config.OrderRateInterval;
        while (times.Count > 0 && times.Peek() < cutoff)
        {
            times.Dequeue();
        }

        if (times.Count >= max)
        {
            return false;
        }

        times.Enqueue(now);
        return true;
    }

    private void Deny(Order order, string reason)
    {
        DeniedCount++;
        if (_config.LogDenials)
        {
            Log.LogWarning("Denied {ClientOrderId}: {Reason}", order.ClientOrderId, reason);
        }

        OrderDenied denied = new(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, reason, Guid.NewGuid(), Clock.Timestamp, Clock.Timestamp);
        _bus.Send(Endpoints.OrderCoordinatorProcess, denied);
    }

    private void RejectModify(Order order, string reason)
    {
        DeniedCount++;
        if (_config.LogDenials)
        {
            Log.LogWarning("Modify rejected for {ClientOrderId}: {Reason}", order.ClientOrderId, reason);
        }

        OrderModifyRejected rejected = new(order.ModuleHostId, order.StrategyId, order.MarketKey, order.ClientOrderId, order.VenueOrderId, order.AccountId, reason, Guid.NewGuid(), Clock.Timestamp, Clock.Timestamp);
        _bus.Send(Endpoints.OrderCoordinatorProcess, rejected);
    }

    private void Forward(TradingCommand command)
    {
        if (command is SubmitOrder submit) { _dispatchedOrders.Add(submit.Order.ClientOrderId); }
        if (command is SubmitOrderList list)
        {
            foreach (Order leg in list.OrderList.Orders) { _dispatchedOrders.Add(leg.ClientOrderId); }
        }
        _bus.Send(Endpoints.OrderCoordinatorExecute, command);
    }
}
