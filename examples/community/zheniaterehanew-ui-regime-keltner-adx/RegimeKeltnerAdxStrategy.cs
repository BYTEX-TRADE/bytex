using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.RegimeKeltnerAdx;

public sealed record RegimeKeltnerAdxConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int KeltnerPeriod { get; init; } = 20;

    public decimal KeltnerMultiplier { get; init; } = 1.5m;

    public int AtrPeriod { get; init; } = 14;

    public int AdxPeriod { get; init; } = 14;

    public decimal AdxThreshold { get; init; } = 18m;

    public int RsiPeriod { get; init; } = 14;

    public decimal RsiMin { get; init; } = 52m;

    public decimal RsiMax { get; init; } = 78m;

    public decimal RiskPerTradeFraction { get; init; } = 0.005m;

    public decimal TrailingAtrMultiplier { get; init; } = 2.5m;

    public decimal MaxPositionQty { get; init; } = 1.5m;

    public decimal MinPositionQty { get; init; } = 0.05m;

    public decimal MaxDrawdownFraction { get; init; } = 0.05m;

    public decimal ReferenceEquity { get; init; } = 1_000_000m;

    public int CooldownBars { get; init; } = 5;
}

/// <summary>
/// Regime-filtered Keltner Channel breakout strategy with ADX directional confirmation,
/// RSI momentum guard, pure-decimal ATR volatility position sizing, Chandelier trailing
/// exit, and a drawdown circuit breaker.
/// </summary>
public sealed class RegimeKeltnerAdxStrategy : Strategy<RegimeKeltnerAdxConfig>
{
    private readonly KeltnerChannel _keltner;
    private readonly AverageTrueRange _atr;
    private readonly AverageDirectionalIndex _adx;
    private readonly RelativeStrengthIndex _rsi;

    private Instrument? _instrument;
    private decimal _highestCloseSinceEntry;
    private decimal _entryPrice;
    private decimal _peakEquity;
    private decimal _realizedPnlEstimate;
    private int _barsSinceExit;
    private bool _circuitBreakerTripped;

    public RegimeKeltnerAdxStrategy(RegimeKeltnerAdxConfig config)
        : base(config)
    {
        _keltner = new KeltnerChannel(config.KeltnerPeriod, config.KeltnerMultiplier, config.AtrPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _adx = new AverageDirectionalIndex(config.AdxPeriod);
        _rsi = new RelativeStrengthIndex(config.RsiPeriod);
        _peakEquity = config.ReferenceEquity;
        _barsSinceExit = config.CooldownBars;
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. No bars will be subscribed.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _keltner);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _adx);
        RegisterIndicatorForBars(Config.CandleSeries, _rsi);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || !_keltner.IsInitialized || !_atr.IsInitialized || !_adx.IsInitialized || !_rsi.IsInitialized)
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal atr = _atr.Value;
        if (close <= 0m || atr <= 0m)
        {
            return;
        }

        if (Portfolio.IsNetLong(Config.MarketKey))
        {
            if (close > _highestCloseSinceEntry)
            {
                _highestCloseSinceEntry = close;
            }

            decimal trailingStop = _highestCloseSinceEntry - Config.TrailingAtrMultiplier * atr;
            bool hitTrailingStop = close <= trailingStop;
            bool trendReversed = close < _keltner.Middle && _adx.MinusDi > _adx.PlusDi;

            if (hitTrailingStop || trendReversed)
            {
                CloseAllPositions(Config.MarketKey);
                _barsSinceExit = 0;
                _highestCloseSinceEntry = 0m;
            }

            return;
        }

        _barsSinceExit++;
        if (_circuitBreakerTripped || _barsSinceExit < Config.CooldownBars)
        {
            return;
        }

        bool bullishRegime = _adx.Value >= Config.AdxThreshold && _adx.PlusDi > _adx.MinusDi;
        bool keltnerBreakout = close > _keltner.Upper;
        bool healthyMomentum = _rsi.Value >= Config.RsiMin && _rsi.Value <= Config.RsiMax;

        if (bullishRegime && keltnerBreakout && healthyMomentum && Portfolio.IsFlat(Config.MarketKey))
        {
            decimal currentEquity = Math.Max(1m, Config.ReferenceEquity + _realizedPnlEstimate);
            decimal riskBudget = currentEquity * Config.RiskPerTradeFraction;
            decimal stopDistance = Config.TrailingAtrMultiplier * atr;
            decimal rawQty = stopDistance > 0m ? riskBudget / stopDistance : Config.MinPositionQty;
            decimal clampedQty = Math.Clamp(rawQty, Config.MinPositionQty, Config.MaxPositionQty);

            // Cap quantity to 20% of equity notional to prevent over-concentration on low-ATR bars.
            decimal maxNotionalQty = (currentEquity * 0.20m) / close;
            decimal finalQty = Math.Min(clampedQty, maxNotionalQty);
            finalQty = Math.Round(finalQty, 4, MidpointRounding.ToZero);

            if (finalQty >= Config.MinPositionQty)
            {
                _highestCloseSinceEntry = close;
                _entryPrice = close;
                SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(finalQty)));
            }
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.OrderSide == OrderSide.Buy)
        {
            _entryPrice = e.LastPx.Value;
        }
        else if (e.OrderSide == OrderSide.Sell && _entryPrice > 0m)
        {
            _realizedPnlEstimate += (e.LastPx.Value - _entryPrice) * e.LastQty.Value;
            decimal equity = Config.ReferenceEquity + _realizedPnlEstimate;
            if (equity > _peakEquity)
            {
                _peakEquity = equity;
            }

            decimal drawdown = _peakEquity > 0m ? (_peakEquity - equity) / _peakEquity : 0m;
            if (drawdown >= Config.MaxDrawdownFraction)
            {
                _circuitBreakerTripped = true;
                Log.LogWarning("Drawdown circuit breaker tripped at {Drawdown:P2}.", drawdown);
            }
        }

        Log.LogInformation("Filled {Side} {Qty} @ {Px} ({Liquidity})", e.OrderSide, e.LastQty, e.LastPx, e.LiquiditySide);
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
