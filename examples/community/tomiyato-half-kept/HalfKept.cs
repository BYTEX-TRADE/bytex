using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Orders;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Plugins;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Tomiyato.HalfKept;

public sealed class HalfKeptPlugin : IPlugin
{
    public string Id => "tomiyato.half-kept";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}

public sealed record HalfKeptConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>How many bars describe a normal bar, the current one included.</summary>
    public int Window { get; init; } = 100;

    /// <summary>How many standard deviations above the mean a bar's return must be to count as a jump.</summary>
    public decimal Jump { get; init; } = 3m;

    /// <summary>How many bars the entry rests one tick under the jump's close before it is withdrawn.</summary>
    public int EntryBars { get; init; } = 3;

    /// <summary>How many bars a position may last.</summary>
    public int MaxBars { get; init; } = 72;

    /// <summary>What a stop-out may cost before fees, in percent of the free balance.</summary>
    public decimal RiskPercent { get; init; } = 0.5m;

    /// <summary>The largest position, in percent of the free balance.</summary>
    public decimal CapPercent { get; init; } = 50m;
}

/// <summary>
/// Buys the retest of an unusually strong bar and stays only while the market keeps at least half of its gain.
/// Long only, one position at a time.
/// </summary>
public sealed class HalfKept : Strategy<HalfKeptConfig>
{
    private readonly RollingWindow _returns;
    private Instrument? _instrument;
    private decimal _previousClose;
    private ClientOrderId? _entry;
    private Price _stop;
    private int _entryAge;
    private int _heldBars;
    private decimal _protected;

    public HalfKept(HalfKeptConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.Window, 2);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.Jump);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.EntryBars, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MaxBars, 1);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.RiskPercent);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.CapPercent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.CapPercent, 99m); // the rest pays the entry fee
        _returns = new RollingWindow(config.Window);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        bool jumped = IsJump(bar.Close.Value);
        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            _heldBars++;
            if (_heldBars >= Config.MaxBars)
            {
                CancelAllOrders(Config.MarketKey);
                CloseAllPositions(Config.MarketKey);
            }

            return;
        }

        if (_entry is { } id)
        {
            _entryAge++;
            if (_entryAge >= Config.EntryBars && Cache.Order(id) is { IsOpen: true } resting)
            {
                CancelOrder(resting);
            }

            return;
        }

        if (jumped)
        {
            RestEntry(bar);
        }
    }

    protected override void OnPositionOpened(PositionOpened e) => Protect(e.Quantity.Value);

    protected override void OnPositionChanged(PositionChanged e) => Protect(e.Quantity.Value);

    protected override void OnOrderCanceled(OrderCanceled e) => Forget(e.ClientOrderId);

    protected override void OnOrderRejected(OrderRejected e) => Refused(e.ClientOrderId, e.Reason);

    protected override void OnOrderDenied(OrderDenied e) => Refused(e.ClientOrderId, e.Reason);

    protected override void OnPositionClosed(PositionClosed e)
    {
        // Whatever is left of the entry must not open a second position under the old stop.
        CancelAllOrders(Config.MarketKey);
        _entry = null;
        _heldBars = 0;
        _protected = 0m;
    }

    protected override void OnStop()
    {
        if (_instrument is not null)
        {
            CancelAllOrders(Config.MarketKey);
            CloseAllPositions(Config.MarketKey);
        }
    }

    protected override void OnReset()
    {
        base.OnReset();
        _returns.Clear();
        _previousClose = 0m;
        _entry = null;
        _entryAge = 0;
        _heldBars = 0;
        _protected = 0m;
    }

    /// <summary>Every part of the entry gets its stop as it fills, so a part-filled position is never unprotected.</summary>
    private void Protect(decimal quantity)
    {
        if (quantity > _protected)
        {
            Quantity added = _instrument!.MakeQuantity(quantity - _protected);
            _protected = quantity;
            SubmitOrder(OrderFactory.StopMarket(Config.MarketKey, OrderSide.Sell, added, _stop, reduceOnly: true));
        }
        else if (_entry is { } id && Cache.Order(id) is { IsOpen: true } resting)
        {
            CancelOrder(resting); // the position is already leaving: nothing more may join it
        }
    }

    /// <summary>
    /// A venue refuses a stop the market has already passed, which happens when the bar that fills the entry keeps
    /// falling. The position is then past its exit with nothing guarding it, so it leaves at the market.
    /// </summary>
    private void Refused(ClientOrderId id, string reason)
    {
        Forget(id);
        if (id != _entry && Cache.Order(id) is { Type: OrderType.StopMarket } && !Portfolio.IsFlat(Config.MarketKey))
        {
            Log.LogWarning("Stop {Id} refused ({Reason}). Closing the position.", id, reason);
            CancelAllOrders(Config.MarketKey);
            CloseAllPositions(Config.MarketKey);
        }
    }

    private void Forget(ClientOrderId id)
    {
        if (id == _entry && Portfolio.IsFlat(Config.MarketKey))
        {
            _entry = null;
        }
    }

    private bool IsJump(decimal close)
    {
        decimal previous = _previousClose;
        _previousClose = close;
        if (previous == 0m)
        {
            return false;
        }

        decimal change = close / previous - 1m;
        _returns.Add(change);
        return _returns.IsFull && change - _returns.Average > Config.Jump * _returns.StandardDeviation();
    }

    private void RestEntry(Bar bar)
    {
        // One tick under the close and post-only: at the close itself the order would be marketable the moment it is
        // sent, and a bar backtest would hand out the close as a fill. Here the market has to come back for it.
        Price limit = _instrument!.MakePrice(bar.Close.Value - _instrument.PriceIncrement.Value);
        _stop = _instrument.MakePrice((bar.Open.Value + bar.Close.Value) / 2m);
        decimal distance = limit.Value - _stop.Value;
        decimal free = Portfolio.Account(Config.MarketKey.Venue)?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;
        if (distance <= 0m || free <= 0m)
        {
            return;
        }

        decimal size = Math.Min(free * Config.RiskPercent / 100m / distance, free * Config.CapPercent / 100m / limit.Value);
        Quantity quantity = _instrument.MakeQuantity(size);
        if (quantity.IsZero || quantity < (_instrument.MinQuantity ?? quantity))
        {
            return;
        }

        LimitOrder entry = OrderFactory.Limit(Config.MarketKey, OrderSide.Buy, quantity, limit, postOnly: true);
        _entry = entry.ClientOrderId;
        _entryAge = 0;
        _heldBars = 0;
        SubmitOrder(entry);
    }
}
