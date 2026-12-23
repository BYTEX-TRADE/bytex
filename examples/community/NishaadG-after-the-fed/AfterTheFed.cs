using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.AfterTheFed;

public sealed record AfterTheFedConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>When each statement comes out, in UTC and in order.</summary>
    public required IReadOnlyList<UnixNanos> Statements { get; init; }

    /// <summary>How long after a statement only the range is recorded.</summary>
    public TimeSpan Watch { get; init; } = TimeSpan.FromMinutes(90);

    /// <summary>How long after the watch an entry may still happen.</summary>
    public TimeSpan EntryWindow { get; init; } = TimeSpan.FromHours(6);

    /// <summary>How long after the statement a position is closed, whatever it is worth.</summary>
    public TimeSpan CloseAfter { get; init; } = TimeSpan.FromHours(24);

    /// <summary>Share of the balance lost if the stop fills at its own price.</summary>
    public decimal RiskPerTrade { get; init; } = 0.005m;

    /// <summary>Largest position, as a multiple of the balance.</summary>
    public decimal MaxLeverage { get; init; } = 1m;
}

/// <summary>
/// Records the range Bitcoin trades in after a Federal Reserve statement, then follows the first candle that closes
/// outside it. One trade a statement, a stop on the far side of the range, out within a day.
/// </summary>
public sealed class AfterTheFed : Strategy<AfterTheFedConfig>
{
    private Instrument? _instrument;
    private int _next;
    private int _watched;
    private decimal _high;
    private decimal _low;
    private bool _done;
    private bool _leaving;
    private Price? _stop;
    private ClientOrderId? _entry;

    public AfterTheFed(AfterTheFedConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        TimeSpan candle = config.CandleSeries.Spec.Interval;
        if (config.Watch < candle || config.Watch.Ticks % candle.Ticks != 0)
        {
            throw new ArgumentException($"Watch has to be a whole number of {candle} candles.", nameof(config));
        }

        if (config.EntryWindow < candle || config.CloseAfter <= config.Watch + config.EntryWindow)
        {
            throw new ArgumentException("CloseAfter has to come after the watch and the entry window.", nameof(config));
        }

        if (config.RiskPerTrade is <= 0m or >= 1m || config.MaxLeverage <= 0m)
        {
            throw new ArgumentException("RiskPerTrade has to be between 0 and 1, and MaxLeverage above 0.", nameof(config));
        }

        for (int i = 1; i < config.Statements.Count; i++)
        {
            if (config.Statements[i] <= config.Statements[i - 1] + config.CloseAfter)
            {
                throw new ArgumentException("Statements have to be in order, and further apart than CloseAfter.", nameof(config));
            }
        }
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. Nothing will be traded.", Config.MarketKey);
            return;
        }

        // After a restart, a trade that is still running keeps its own exit. One whose exit was missed closes on the next candle.
        MoveOn(Clock.Timestamp);
        _leaving |= Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId)
            .Any(p => _next == Config.Statements.Count || p.TsOpened <= Config.Statements[_next]);

        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (MoveOn(bar.EventTime) || _leaving)
        {
            Leave();
            if (_leaving)
            {
                return;
            }
        }

        if (_instrument is null || _next == Config.Statements.Count || bar.EventTime <= Config.Statements[_next])
        {
            return;
        }

        // A candle is stamped with the time it closed, so the first one after a statement covers its first minutes.
        TimeSpan since = bar.EventTime - Config.Statements[_next];
        if (since <= Config.Watch)
        {
            _high = _watched == 0 ? bar.High.Value : Math.Max(_high, bar.High.Value);
            _low = _watched == 0 ? bar.Low.Value : Math.Min(_low, bar.Low.Value);
            _watched++;
            return;
        }

        if (!_done && since <= Config.Watch + Config.EntryWindow && (bar.Close.Value > _high || bar.Close.Value < _low))
        {
            _done = true;
            Enter(bar.Close.Value);
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        Log.LogInformation("Filled {Side} {Qty} @ {Px}", e.OrderSide, e.LastQty, e.LastPx);

        // Every part of the entry gets its own stop as soon as it fills, so no part of it is ever held without one.
        if (e.ClientOrderId == _entry && _stop is { } trigger)
        {
            OrderSide side = e.IsBuy ? OrderSide.Sell : OrderSide.Buy;
            SubmitOrder(OrderFactory.StopMarket(Config.MarketKey, side, e.LastQty, trigger, reduceOnly: true, tags: ["STOP"]));
        }
    }

    protected override void OnOrderRejected(OrderRejected e) => StopRefused(e.ClientOrderId, e.Reason);

    protected override void OnOrderDenied(OrderDenied e) => StopRefused(e.ClientOrderId, e.Reason);

    protected override void OnStop() => Leave();

    protected override void OnReset()
    {
        base.OnReset();
        _next = 0;
        _leaving = false;
        ClearRange();
    }

    private void Enter(decimal close)
    {
        // Every candle of the watch has to be there. A node started halfway through it does not know the range.
        if (_watched != Config.Watch.Ticks / Config.CandleSeries.Spec.Interval.Ticks)
        {
            Log.LogWarning("Skipped the statement at {Statement}: {Count} candles of the watch arrived", Config.Statements[_next], _watched);
            return;
        }

        bool up = close > _high;
        decimal stop = up ? _low : _high;
        decimal balance = Portfolio.Account(Config.MarketKey.Venue)?.BalanceTotal(_instrument!.SettlementCurrency)?.Amount ?? 0m;
        decimal size = Math.Min(balance * Config.RiskPerTrade / Math.Abs(close - stop), balance * Config.MaxLeverage / close);
        Quantity quantity = _instrument!.MakeQuantity(size);
        if (quantity.IsZero || (_instrument.MinQuantity is { } least && quantity < least) || (_instrument.MinNotional is { } value && quantity.Value * close < value.Amount))
        {
            Log.LogWarning("Skipped the statement at {Statement}: {Size} is below the smallest order", Config.Statements[_next], size);
            return;
        }

        MarketOrder order = OrderFactory.Market(Config.MarketKey, up ? OrderSide.Buy : OrderSide.Sell, quantity, tags: ["ENTRY"]);
        _entry = order.ClientOrderId;
        _stop = _instrument.MakePrice(stop);
        SubmitOrder(order);
    }

    /// <summary>A position whose stop the venue will not hold is not worth keeping.</summary>
    private void StopRefused(ClientOrderId id, string reason)
    {
        if (Cache.Order(id) is StopMarketOrder)
        {
            Log.LogError("The stop was refused, closing the position: {Reason}", reason);
            Leave();
        }
    }

    /// <summary>
    /// Cancels the stop and closes the position. The exchange can refuse the closing order when the stop is already gone,
    /// so every candle comes back here until nothing is open.
    /// </summary>
    private void Leave()
    {
        if (_instrument is null)
        {
            return;
        }

        List<Order> working = Cache.Orders(marketKey: Config.MarketKey, strategyId: StrategyId).Where(o => !o.IsClosed).ToList();
        _leaving = working.Count > 0 || Cache.PositionsOpen(marketKey: Config.MarketKey, strategyId: StrategyId).Count > 0;

        // One closing order at a time. If this one does not close everything, the next candle sends another.
        if (!_leaving || working.Any(o => o is MarketOrder { IsReduceOnly: true }))
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }

    /// <summary>Goes on to the first statement whose exit is still ahead. True if there was one to leave behind.</summary>
    private bool MoveOn(UnixNanos now)
    {
        int before = _next;
        while (_next < Config.Statements.Count && now >= Config.Statements[_next] + Config.CloseAfter)
        {
            _next++;
            ClearRange();
        }

        return _next != before;
    }

    private void ClearRange()
    {
        _watched = 0;
        _high = 0m;
        _low = 0m;
        _done = false;
        _stop = null;
        _entry = null;
    }
}
