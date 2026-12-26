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
using Microsoft.Extensions.Logging;

namespace ReboundSpeed;

public sealed record ReboundSpeedConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Bars searched for the peak, the newest one included.</summary>
    public int LookbackBars { get; init; } = 168;

    /// <summary>Smallest fall that counts, as a fraction of the peak.</summary>
    public decimal MinDrop { get; init; } = 0.05m;

    /// <summary>Shortest fall that counts.</summary>
    public int MinFallBars { get; init; } = 3;

    /// <summary>Bars after which an open position is closed at market.</summary>
    public int MaxHoldBars { get; init; } = 168;

    /// <summary>Fraction of the quote balance lost if the stop fills at its price, assumed costs included.</summary>
    public decimal RiskFraction { get; init; } = 0.01m;

    /// <summary>Assumed cost of one side, used only for sizing.</summary>
    public decimal CostPerSide { get; init; } = 0.0015m;

    /// <summary>Largest share of the quote balance spent on one position.</summary>
    public decimal MaxBalanceShare { get; init; } = 0.95m;

    /// <summary>False also takes the slow rebounds, which shows what the speed rule adds.</summary>
    public bool OnlyFast { get; init; } = true;
}

/// <summary>
/// Buys when half of a sharp fall is recovered at least as quickly as it was lost. The stop rests at the trough and
/// the position is closed after a fixed number of bars. Spot, long only, one position at a time.
/// </summary>
public sealed class ReboundSpeedStrategy : Strategy<ReboundSpeedConfig>
{
    private readonly ReboundDetector _detector;
    private Instrument? _instrument;
    private ClientOrderId? _entryId;
    private ClientOrderId? _stopId;
    private Price? _stopPrice;
    private int _barsHeld;

    public ReboundSpeedStrategy(ReboundSpeedConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MaxHoldBars, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.RiskFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.RiskFraction, 0.05m);
        ArgumentOutOfRangeException.ThrowIfNegative(config.CostPerSide);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxBalanceShare, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(config.MaxBalanceShare, 1m);
        _detector = new ReboundDetector(config.LookbackBars, config.MinDrop, config.MinFallBars);
    }

    /// <summary>
    /// Quantity whose loss between entry and stop, with costs on both sides, is the risk budget.
    /// The balance share caps it, so a very near stop cannot ask for more than the account holds.
    /// </summary>
    public static decimal Size(decimal balance, decimal entry, decimal stop, ReboundSpeedConfig config)
    {
        if (balance <= 0m || stop <= 0m || entry <= stop)
        {
            return 0m;
        }

        decimal lossPerUnit = entry - stop + (entry + stop) * config.CostPerSide;
        return Math.Min(balance * config.RiskFraction / lossPerUnit, balance * config.MaxBalanceShare / entry);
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
        // The detector sees every bar, also while a position is open, so its window never has a hole.
        Rebound? rebound = _detector.Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            if (++_barsHeld >= Config.MaxHoldBars)
            {
                CancelAllOrders(Config.MarketKey);
                CloseAllPositions(Config.MarketKey);
            }

            return;
        }

        if (rebound is null || _instrument is null || _entryId is not null || (Config.OnlyFast && !rebound.IsFast))
        {
            return;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        decimal balance = account?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;
        Quantity quantity = _instrument.MakeQuantity(Size(balance, bar.Close.Value, rebound.Trough, Config));
        if (quantity.Value <= 0m || (_instrument.MinNotional is { } least && quantity.Value * bar.Close.Value < least.Amount))
        {
            return;
        }

        _stopPrice = _instrument.MakePrice(rebound.Trough);
        MarketOrder entry = OrderFactory.Market(Config.MarketKey, OrderSide.Buy, quantity);
        _entryId = entry.ClientOrderId;
        Log.LogInformation("Rebound: fall {Fall} bars, rise {Rise} bars, peak {Peak}, trough {Trough}", rebound.FallBars, rebound.RiseBars, rebound.Peak, rebound.Trough);
        SubmitOrder(entry);
    }

    protected override void OnOrderEvent(OrderEvent e)
    {
        if (e.ClientOrderId == _entryId && Cache.Order(e.ClientOrderId) is { IsClosed: true, FilledQuantity.Value: 0m })
        {
            _entryId = null; // Refused or cancelled without a fill: the next rebound may try again.
        }
        else if (e.ClientOrderId == _stopId && (e is OrderDenied || e is OrderRejected) && Portfolio.IsNetLong(Config.MarketKey))
        {
            Log.LogWarning("Stop {Stop} was refused. Closing the position instead of holding it without one.", e.ClientOrderId);
            CloseAllPositions(Config.MarketKey);
        }
    }

    protected override void OnPositionOpened(PositionOpened e) => Protect();

    protected override void OnPositionChanged(PositionChanged e) => Protect();

    protected override void OnPositionClosed(PositionClosed e)
    {
        CancelAllOrders(Config.MarketKey);
        _entryId = null;
        _stopId = null;
        _barsHeld = 0;
    }

    /// <summary>
    /// Once the entry is final, one stop covers everything it bought. It is reduce-only: the position is already open
    /// here but the account state that carries the bought coins is published after this event, so a plain sell stop
    /// would be denied for insufficient balance.
    /// </summary>
    private void Protect()
    {
        if (_stopId is not null || _entryId is not { } id || _stopPrice is not { } trigger || Cache.Order(id) is not { IsClosed: true } entry)
        {
            return;
        }

        StopMarketOrder stop = OrderFactory.StopMarket(Config.MarketKey, OrderSide.Sell, entry.FilledQuantity, trigger, reduceOnly: true);
        _stopId = stop.ClientOrderId;
        SubmitOrder(stop);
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

    protected override void OnReset()
    {
        base.OnReset();
        _detector.Reset();
        _entryId = null;
        _stopId = null;
        _stopPrice = null;
        _barsHeld = 0;
    }
}

/// <summary>Lets the CLI load this assembly from a plugin directory.</summary>
public sealed class ReboundSpeedPlugin : IPlugin
{
    public string Id => "community.kaanerennn.rebound-speed";

    public string Version => "1.0.0";

    public void Register(IPluginRegistry registry)
    {
    }
}
