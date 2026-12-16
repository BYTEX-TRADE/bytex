using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.DrawdownGuardedEma;

public sealed record DrawdownGuardedEmaCrossConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int FastPeriod { get; init; } = 10;

    public int SlowPeriod { get; init; } = 30;

    /// <summary>Fixed quantity per entry; also the hard position cap (one entry, never pyramided).</summary>
    public decimal TradeSize { get; init; } = 0.5m;

    /// <summary>Equity the drawdown is measured against before any PnL accrues.</summary>
    public decimal StartingEquity { get; init; } = 1_000_000m;

    /// <summary>Halt and flatten when equity falls this percent below its peak.</summary>
    public decimal MaxDrawdownPercent { get; init; } = 2m;

    /// <summary>Bars to stay halted after a guard trip before entries are allowed again.</summary>
    public int CooldownBars { get; init; } = 240;
}

/// <summary>
/// EMA-cross trend follower with a hard max-drawdown halt. Long while fast EMA
/// is above slow EMA, flat below it — but if equity (starting equity + realized
/// + unrealized PnL on the market) draws down MaxDrawdownPercent from its peak,
/// the guard flattens the position and blocks new entries for CooldownBars.
/// The guard, not the signal, owns the halt: a cross during cooldown is ignored.
/// </summary>
public sealed class DrawdownGuardedEmaCross : Strategy<DrawdownGuardedEmaCrossConfig>
{
    private readonly ExponentialMovingAverage _fast;
    private readonly ExponentialMovingAverage _slow;
    private Instrument? _instrument;
    private decimal _peakEquity;
    private int _cooldownRemaining;

    public DrawdownGuardedEmaCross(DrawdownGuardedEmaCrossConfig config)
        : base(config)
    {
        _fast = new ExponentialMovingAverage(config.FastPeriod);
        _slow = new ExponentialMovingAverage(config.SlowPeriod);
        _peakEquity = config.StartingEquity;
    }

    /// <summary>True while the guard is tripped and entries are blocked.</summary>
    public bool GuardTripped => _cooldownRemaining > 0;

    /// <summary>Number of times the guard has tripped this run.</summary>
    public int GuardTrips { get; private set; }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found; stopping", Config.MarketKey);
            Stop();
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _fast);
        RegisterIndicatorForBars(Config.CandleSeries, _slow);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (!_fast.IsInitialized || !_slow.IsInitialized || _instrument is null)
        {
            return;
        }

        if (CheckGuard())
        {
            return;
        }

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
            return;
        }

        if (_fast.Value > _slow.Value)
        {
            if (Portfolio.IsFlat(Config.MarketKey))
            {
                SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(Config.TradeSize)));
            }
        }
        else if (_fast.Value < _slow.Value)
        {
            if (Portfolio.IsNetLong(Config.MarketKey))
            {
                CloseAllPositions(Config.MarketKey);
            }
        }
    }

    /// <summary>Returns true on the bar the guard trips (position flattened, cooldown armed).</summary>
    private bool CheckGuard()
    {
        decimal equity = Config.StartingEquity
            + (Portfolio.RealizedPnl(Config.MarketKey)?.Amount ?? 0m)
            + (Portfolio.UnrealizedPnl(Config.MarketKey)?.Amount ?? 0m);
        if (equity > _peakEquity)
        {
            _peakEquity = equity;
        }

        decimal drawdownPercent = _peakEquity == 0m ? 0m : (_peakEquity - equity) / _peakEquity * 100m;
        if (drawdownPercent < Config.MaxDrawdownPercent || _cooldownRemaining > 0)
        {
            return false;
        }

        GuardTrips++;
        _cooldownRemaining = Config.CooldownBars;
        // Re-base the peak at the halt so re-entry is judged from here, not from a stale high.
        _peakEquity = equity;
        Log.LogWarning(
            "Drawdown guard tripped: equity {Equity} is {Drawdown}% below peak; flattening, cooldown {Bars} bars",
            equity, drawdownPercent, Config.CooldownBars);
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
        return true;
    }

    protected override void OnOrderFilled(OrderFilled e) =>
        Log.LogInformation("Filled {Side} {Qty} @ {Px} ({Liquidity})", e.OrderSide, e.LastQty, e.LastPx, e.LiquiditySide);

    protected override void OnStop()
    {
        CancelAllOrders(Config.MarketKey);
        CloseAllPositions(Config.MarketKey);
    }
}
