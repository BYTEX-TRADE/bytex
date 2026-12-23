using System.Globalization;
using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Positions;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Abstradeapi.AlgoGuard;

public sealed record AlgoGuardBreakoutConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Bars in the Donchian channel whose prior high a close has to clear.</summary>
    public int ChannelBars { get; init; } = 40;

    public int AtrBars { get; init; } = 20;

    /// <summary>Stop distance below the filled average entry, in ATRs.</summary>
    public decimal StopAtrs { get; init; } = 1.5m;

    /// <summary>Take-profit distance above the filled average entry, in ATRs.</summary>
    public decimal TargetAtrs { get; init; } = 3m;

    /// <summary>Percent of the free quote balance risked if the stop is reached, before fees.</summary>
    public decimal RiskPercent { get; init; } = 1m;

    /// <summary>Most of the free quote balance one position may use, in percent.</summary>
    public decimal MaxBalancePercent { get; init; } = 25m;

    /// <summary>How long the entry order is worked in slices.</summary>
    public TimeSpan EntryHorizon { get; init; } = TimeSpan.FromHours(12);

    /// <summary>How often a slice of the entry order goes out.</summary>
    public TimeSpan EntryInterval { get; init; } = TimeSpan.FromHours(4);

    /// <summary>Slippage in basis points from the arrival price that trips the execution breaker. Zero disables it.</summary>
    public decimal MaxSlippageBps { get; init; } = 25m;
}

/// <summary>
/// Buys a Donchian breakout with a stop and a target at a fixed reward-to-risk, but places the entry as an
/// execution instruction worked in paced slices rather than one market order. A slippage circuit breaker pulls the
/// remaining slices when the price the entry is getting drifts too far from where it arrived. The idea is that a
/// breakout either fills without the market running away or stops early at the cost of one slice instead of paying
/// for the whole size at whatever the move became. Exits are attached to the filled position: a reduce-only
/// stop-market and a reduce-only limit target, each cancelling the other when one fills.
/// </summary>
public sealed class AlgoGuardBreakout : Strategy<AlgoGuardBreakoutConfig>, INeedsOrderSchedules
{
    private readonly DonchianChannel _channel;
    private readonly AverageTrueRange _atr;
    private Instrument? _instrument;
    private ClientOrderId? _entry;
    private PositionId? _protectedFor;
    private int _entries;
    private int _halts;

    public AlgoGuardBreakout(AlgoGuardBreakoutConfig config)
        : base(config)
    {
        _channel = new DonchianChannel(config.ChannelBars, excludeCurrent: true);
        _atr = new AverageTrueRange(config.AtrBars);
    }

    public int Entries => _entries;

    public int Halts => _halts;

    public IEnumerable<OrderSchedule> RequiredOrderSchedules()
    {
        yield return new PacedExecutionSchedule(new PacedExecutionScheduleConfig
        {
            Horizon = Config.EntryHorizon,
            Interval = Config.EntryInterval,
            MaxSlippageBps = Config.MaxSlippageBps,
        });
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _channel);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        SubscribeBars(Config.CandleSeries);
        SubscribeSignal(PacedExecutionSchedule.HaltedSignal);
    }

    protected override void OnSignal(Signal signal)
    {
        if (signal.Name != PacedExecutionSchedule.HaltedSignal)
        {
            return;
        }

        _halts++;
        Log.LogWarning("Execution breaker tripped: filled entry is {Bps} bps from arrival; remaining slices pulled", signal.Value);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        if (_entry is { } working)
        {
            TrackEntry(working);
            return;
        }

        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            Protect();
            return;
        }

        if (_entry is not null || !_channel.IsInitialized || !_atr.IsInitialized)
        {
            return;
        }

        if (Cache.OrdersOpen(marketKey: Config.MarketKey, strategyId: StrategyId)
                .Any(o => o.Tags.Contains("ALGO_GUARD_STOP") || o.Tags.Contains("ALGO_GUARD_TP")))
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal stopDistance = _atr.Value * Config.StopAtrs;
        if (close <= _channel.Upper || stopDistance <= 0m || stopDistance >= close)
        {
            return;
        }

        decimal free = Cache.AccountForVenue(_instrument.Venue)?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;
        decimal size = Math.Min(free * Config.RiskPercent / 100m / stopDistance, free * Config.MaxBalancePercent / 100m / close);
        size = Math.Floor(size / _instrument.SizeIncrement.Value) * _instrument.SizeIncrement.Value;
        if (size <= 0m || size < (_instrument.MinQuantity?.Value ?? 0m))
        {
            return;
        }

        Dictionary<string, string> pace = new(StringComparer.Ordinal)
        {
            [PacedExecutionSchedule.HorizonParam] = Config.EntryHorizon.ToString("c", CultureInfo.InvariantCulture),
            [PacedExecutionSchedule.IntervalParam] = Config.EntryInterval.ToString("c", CultureInfo.InvariantCulture),
            [PacedExecutionSchedule.MaxSlippageParam] = Config.MaxSlippageBps.ToString(CultureInfo.InvariantCulture),
        };
        Order entry = OrderFactory.Market(
            Config.MarketKey,
            OrderSide.Buy,
            _instrument.MakeQuantity(size),
            orderScheduleId: PacedExecutionSchedule.DefaultOrderScheduleId,
            orderScheduleParams: pace,
            tags: ["ALGO_GUARD_ENTRY"]);
        _entry = entry.ClientOrderId;
        _entries++;
        SubmitOrder(entry);
    }

    private void TrackEntry(ClientOrderId parentId)
    {
        IReadOnlyList<Order> slices = Cache.OrdersForExecSpawn(parentId);
        Order? parent = Cache.Order(parentId);
        if (parent is null)
        {
            _entry = null;
            return;
        }

        // The entry is finished when the breaker pulled it or every slice has filled: the parent order itself is a
        // routing instruction and never fills, so it is the slice quantities and the parent's status that say so.
        decimal filled = slices.Sum(s => s.FilledQuantity.Value);
        bool pulled = parent.Status is OrderStatus.Canceled or OrderStatus.Rejected;
        bool complete = pulled || filled >= parent.Quantity.Value;
        if (!complete)
        {
            return;
        }

        if (filled > 0m)
        {
            Log.LogInformation("Paced entry {Parent} finished: {Filled} filled over {Slices} slices, {Status}",
                parentId, filled, slices.Count, parent.Status);
        }

        _entry = null;
    }

    private void Protect()
    {
        Position? position = Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId).FirstOrDefault();
        if (position is null || position.Quantity.Value <= 0m)
        {
            _protectedFor = null;
            return;
        }

        if (_protectedFor == position.Id || Cache.OrdersOpen(marketKey: Config.MarketKey, strategyId: StrategyId).Count > 0)
        {
            return;
        }

        decimal stopDistance = _atr.Value * Config.StopAtrs;
        decimal targetDistance = _atr.Value * Config.TargetAtrs;
        if (stopDistance <= 0m || targetDistance <= 0m)
        {
            return;
        }

        decimal average = position.AvgPxOpen;
        Price stopPrice = _instrument!.MakePrice(average - stopDistance);
        Price targetPrice = _instrument.MakePrice(average + targetDistance);
        Quantity quantity = _instrument.MakeQuantity(position.Quantity.Value);

        SubmitOrder(OrderFactory.StopMarket(Config.MarketKey, OrderSide.Sell, quantity, stopPrice, reduceOnly: true, tags: ["ALGO_GUARD_STOP"]), position.Id);
        SubmitOrder(OrderFactory.Limit(Config.MarketKey, OrderSide.Sell, quantity, targetPrice, postOnly: true, reduceOnly: true, tags: ["ALGO_GUARD_TP"]), position.Id);
        _protectedFor = position.Id;
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        _protectedFor = null;
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        Order? order = Cache.Order(e.ClientOrderId);
        if (order is null)
        {
            return;
        }

        bool isStop = order.Tags.Contains("ALGO_GUARD_STOP");
        bool isTarget = order.Tags.Contains("ALGO_GUARD_TP");
        if ((!isStop && !isTarget) || !order.IsClosed)
        {
            return;
        }

        string sibling = isStop ? "ALGO_GUARD_TP" : "ALGO_GUARD_STOP";
        foreach (Order other in Cache.OrdersOpen(marketKey: Config.MarketKey, strategyId: StrategyId))
        {
            if (other.Tags.Contains(sibling))
            {
                CancelOrder(other);
            }
        }
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }
}
