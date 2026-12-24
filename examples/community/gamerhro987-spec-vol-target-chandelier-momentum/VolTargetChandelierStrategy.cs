using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.VolTargetChandelier;

/// <summary>
/// Configuration for <see cref="VolTargetChandelierStrategy"/>.
/// </summary>
public sealed record VolTargetChandelierConfig : StrategyConfig
{
    /// <summary>Target instrument market key.</summary>
    public required MarketKey MarketKey { get; init; }

    /// <summary>Primary candle series driving bar evaluation.</summary>
    public required CandleSeries CandleSeries { get; init; }

    /// <summary>Fast EMA period for trend entry and exit confirmation.</summary>
    public int FastEmaPeriod { get; init; } = 20;

    /// <summary>Slow EMA period for macro trend alignment.</summary>
    public int SlowEmaPeriod { get; init; } = 60;

    /// <summary>ATR lookback period used for volatility sizing and Chandelier stop distance.</summary>
    public int AtrPeriod { get; init; } = 14;

    /// <summary>ADX lookback period used to filter out low-directionality regimes.</summary>
    public int AdxPeriod { get; init; } = 14;

    /// <summary>Minimum ADX value required before opening a new long position.</summary>
    public decimal MinAdx { get; init; } = 20m;

    /// <summary>Reference quote capital (e.g., USDT) used for constant-risk volatility sizing.</summary>
    public decimal ReferenceCapital { get; init; } = 100_000m;

    /// <summary>Fraction of reference capital risked to the initial ATR stop per trade.</summary>
    public decimal RiskPerTradeFraction { get; init; } = 0.005m;

    /// <summary>Hard cap on position notional as a fraction of reference capital.</summary>
    public decimal MaxNotionalFraction { get; init; } = 0.20m;

    /// <summary>Initial hard stop distance in multiples of ATR below entry price.</summary>
    public decimal StopAtrMultiple { get; init; } = 2.0m;

    /// <summary>Chandelier trailing stop distance in multiples of ATR below highest high since entry.</summary>
    public decimal TrailAtrMultiple { get; init; } = 2.5m;

    /// <summary>Maximum number of bars to hold an open position before forcing a time exit.</summary>
    public int MaxHoldBars { get; init; } = 360;

    /// <summary>Number of bars to wait after a losing exit before entering again.</summary>
    public int CooldownBarsAfterLoss { get; init; } = 30;
}

/// <summary>
/// Long-only compiled C# strategy combining dual-EMA + ADX trend filtering,
/// ATR-based constant-risk volatility targeting, a Chandelier high-water trailing stop,
/// a time stop, and a post-loss cooldown.
/// </summary>
public sealed class VolTargetChandelierStrategy : Strategy<VolTargetChandelierConfig>
{
    private readonly ExponentialMovingAverage _fastEma;
    private readonly ExponentialMovingAverage _slowEma;
    private readonly AverageTrueRange _atr;
    private readonly AverageDirectionalIndex _adx;

    private Instrument? _instrument;
    private decimal _entryPrice;
    private decimal _initialStop;
    private decimal _highestSinceEntry;
    private int _barsHeld;
    private int _cooldownRemaining;

    /// <summary>Initializes a new instance of <see cref="VolTargetChandelierStrategy"/>.</summary>
    public VolTargetChandelierStrategy(VolTargetChandelierConfig config)
        : base(config)
    {
        _fastEma = new ExponentialMovingAverage(config.FastEmaPeriod);
        _slowEma = new ExponentialMovingAverage(config.SlowEmaPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _adx = new AverageDirectionalIndex(config.AdxPeriod);
    }

    /// <inheritdoc />
    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _fastEma);
        RegisterIndicatorForBars(Config.CandleSeries, _slowEma);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _adx);
        SubscribeBars(Config.CandleSeries);
    }

    /// <inheritdoc />
    protected override void OnBar(Bar bar)
    {
        if (_instrument is null ||
            !_fastEma.IsInitialized ||
            !_slowEma.IsInitialized ||
            !_atr.IsInitialized ||
            !_adx.IsInitialized)
        {
            return;
        }

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
        }

        decimal close = bar.Close.Value;
        decimal high = bar.High.Value;
        decimal atr = _atr.Value;

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            _barsHeld++;
            if (high > _highestSinceEntry)
            {
                _highestSinceEntry = high;
            }

            decimal chandelierStop = _highestSinceEntry - (Config.TrailAtrMultiple * atr);
            decimal activeStop = Math.Max(_initialStop, chandelierStop);

            bool stopHit = close <= activeStop;
            bool trendLost = _fastEma.Value < _slowEma.Value;
            bool timeExpired = _barsHeld >= Config.MaxHoldBars;

            if (stopHit || trendLost || timeExpired)
            {
                CloseAllPositions(Config.MarketKey);
            }

            return;
        }

        if (!Portfolio.IsFlat(Config.MarketKey) || _cooldownRemaining > 0 || atr <= 0m || close <= 0m)
        {
            return;
        }

        bool uptrend = _fastEma.Value > _slowEma.Value && close > _fastEma.Value;
        bool strongTrend = _adx.Value >= Config.MinAdx;

        if (!uptrend || !strongTrend)
        {
            return;
        }

        decimal stopDistance = Config.StopAtrMultiple * atr;
        if (stopDistance <= 0m)
        {
            return;
        }

        decimal riskBudget = Config.ReferenceCapital * Config.RiskPerTradeFraction;
        decimal volTargetedQty = riskBudget / stopDistance;
        decimal maxCapQty = (Config.ReferenceCapital * Config.MaxNotionalFraction) / close;
        decimal targetQty = Math.Min(volTargetedQty, maxCapQty);

        if (targetQty <= 0m)
        {
            return;
        }

        Quantity orderQty = _instrument.MakeQuantity(targetQty);
        if (orderQty.Value <= 0m)
        {
            return;
        }

        _entryPrice = close;
        _initialStop = close - stopDistance;
        _highestSinceEntry = high;
        _barsHeld = 0;

        SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, orderQty));
    }

    /// <inheritdoc />
    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.OrderSide == OrderSide.Buy)
        {
            _entryPrice = e.LastPx.Value;
            decimal atr = _atr.IsInitialized ? _atr.Value : 0m;
            if (atr > 0m)
            {
                _initialStop = _entryPrice - (Config.StopAtrMultiple * atr);
            }
            _highestSinceEntry = Math.Max(_highestSinceEntry, _entryPrice);
            _barsHeld = 0;
        }
        else if (e.OrderSide == OrderSide.Sell)
        {
            if (e.LastPx.Value < _entryPrice)
            {
                _cooldownRemaining = Config.CooldownBarsAfterLoss;
            }
            _barsHeld = 0;
        }

        Log.LogInformation(
            "Filled {Side} {Qty} @ {Px} ({Liquidity})",
            e.OrderSide,
            e.LastQty,
            e.LastPx,
            e.LiquiditySide);
    }

    /// <inheritdoc />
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
