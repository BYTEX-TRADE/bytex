using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Bytex.Indicators;
using Microsoft.Extensions.Logging;

namespace Bytex.Community.KeltnerMfiSqueeze;

/// <summary>
/// Configuration for <see cref="KeltnerMfiSqueezeStrategy"/>.
/// </summary>
public sealed record KeltnerMfiSqueezeConfig : StrategyConfig
{
    public required MarketKey MarketKey { get; init; }

    public required CandleSeries CandleSeries { get; init; }

    public int BbPeriod { get; init; } = 20;

    public decimal BbStdDev { get; init; } = 2.0m;

    public int KcPeriod { get; init; } = 20;

    public decimal KcAtrMultiplier { get; init; } = 1.5m;

    public int AtrPeriod { get; init; } = 14;

    public int MfiPeriod { get; init; } = 14;

    public decimal MfiEntryThreshold { get; init; } = 55m;

    public int SqueezeMemoryBars { get; init; } = 6;

    public decimal RiskFractionPerTrade { get; init; } = 0.015m;

    public decimal MaxNotionalFraction { get; init; } = 0.50m;

    public decimal StopAtrMultiplier { get; init; } = 2.0m;

    public decimal TrailAtrMultiplier { get; init; } = 2.0m;

    public decimal TrailActivationR { get; init; } = 1.0m;

    public decimal TakeProfitR { get; init; } = 2.5m;

    public int CooldownBarsAfterLoss { get; init; } = 10;

    public decimal MaxDrawdownFraction { get; init; } = 0.10m;
}

/// <summary>
/// Volatility-squeeze breakout strategy combining Bollinger Bands inside Keltner Channels,
/// Money Flow Index (MFI) volume confirmation, ATR risk-normalized position sizing,
/// Chandelier trailing stop, post-loss cooldown, and a max-drawdown circuit breaker.
/// </summary>
public sealed class KeltnerMfiSqueezeStrategy : Strategy<KeltnerMfiSqueezeConfig>
{
    private readonly BollingerBands _bollinger;
    private readonly KeltnerChannel _keltner;
    private readonly AverageTrueRange _atr;
    private readonly MoneyFlowIndex _mfi;

    private Instrument? _instrument;
    private int _barIndex;
    private int _lastSqueezeBar = -1000;
    private int _cooldownUntilBar = -1;

    private decimal _entryPrice;
    private decimal _filledEntryQty;
    private decimal _filledEntryNotional;
    private decimal _entryAtr;
    private decimal _stopPrice;
    private decimal _takeProfitPrice;
    private decimal _highestCloseSinceEntry;
    private bool _trailingActive;
    private bool _exitPending;
    private bool _entryPending;

    private decimal _peakEquity;
    private bool _circuitBreakerTripped;

    public KeltnerMfiSqueezeStrategy(KeltnerMfiSqueezeConfig config)
        : base(config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.BbPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.KcPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.AtrPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MfiPeriod, 2);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.RiskFractionPerTrade);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.StopAtrMultiplier);

        _bollinger = new BollingerBands(config.BbPeriod, config.BbStdDev);
        _keltner = new KeltnerChannel(config.KcPeriod, config.KcAtrMultiplier, config.AtrPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _mfi = new MoneyFlowIndex(config.MfiPeriod);
    }

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found; strategy remains idle.", Config.MarketKey);
            return;
        }

        RegisterIndicatorForBars(Config.CandleSeries, _bollinger);
        RegisterIndicatorForBars(Config.CandleSeries, _keltner);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _mfi);
        SubscribeBars(Config.CandleSeries);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        _barIndex++;
        decimal close = bar.Close.Value;

        if (!_bollinger.IsInitialized || !_keltner.IsInitialized || !_atr.IsInitialized || !_mfi.IsInitialized)
        {
            return;
        }

        decimal equity = EstimateEquity(close);
        if (equity > _peakEquity)
        {
            _peakEquity = equity;
        }

        if (!_circuitBreakerTripped && _peakEquity > 0m && equity <= _peakEquity * (1m - Config.MaxDrawdownFraction))
        {
            _circuitBreakerTripped = true;
            Log.LogWarning("Circuit breaker tripped at bar {Bar}: equity {Equity} vs peak {Peak}", _barIndex, equity, _peakEquity);
            if (!Portfolio.IsFlat(Config.MarketKey) && !_exitPending)
            {
                _exitPending = true;
                CloseAllPositions(Config.MarketKey);
            }

            return;
        }

        // Detect volatility squeeze: Bollinger Bands strictly inside Keltner Channels.
        bool squeezeOn = _bollinger.Upper < _keltner.Upper && _bollinger.Lower > _keltner.Lower;
        if (squeezeOn)
        {
            _lastSqueezeBar = _barIndex;
        }

        if (Portfolio.IsNetLong(Config.MarketKey) && _entryPrice > 0m)
        {
            ManageOpenLong(close);
            return;
        }

        if (_circuitBreakerTripped || _entryPending || _exitPending || !Portfolio.IsFlat(Config.MarketKey))
        {
            return;
        }

        if (_barIndex < _cooldownUntilBar)
        {
            return;
        }

        // Fire when a recent squeeze releases above the Keltner upper band with positive money flow.
        bool recentSqueeze = !squeezeOn && (_barIndex - _lastSqueezeBar) <= Config.SqueezeMemoryBars;
        bool breakoutUp = close > _keltner.Upper;
        bool inflowConfirmed = _mfi.Value >= Config.MfiEntryThreshold;

        if (recentSqueeze && breakoutUp && inflowConfirmed && _atr.Value > 0m)
        {
            decimal qty = ComputeOrderQuantity(close, _atr.Value);
            if (qty <= 0m)
            {
                return;
            }

            _entryPending = true;
            _entryAtr = _atr.Value;
            SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(qty)));
        }
    }

    protected override void OnOrderFilled(OrderFilled e)
    {
        decimal fillPx = e.LastPx.Value;
        if (e.OrderSide == OrderSide.Buy)
        {
            _filledEntryQty += e.LastQty.Value;
            _filledEntryNotional += e.LastQty.Value * fillPx;
            decimal weightedEntry = _filledEntryQty > 0m ? _filledEntryNotional / _filledEntryQty : fillPx;
            bool firstFill = _entryPrice == 0m;
            _entryPrice = weightedEntry;
            if (firstFill)
            {
                _highestCloseSinceEntry = fillPx;
            }

            decimal riskDistance = Math.Max(weightedEntry * 0.0005m, Config.StopAtrMultiplier * _entryAtr);
            _stopPrice = weightedEntry - riskDistance;
            _takeProfitPrice = weightedEntry + Config.TakeProfitR * riskDistance;
            if (firstFill)
            {
                _trailingActive = false;
            }

            if (Cache.Order(e.ClientOrderId)?.IsClosed != false)
            {
                _entryPending = false;
            }

            Log.LogInformation(
                "Entered long {Qty} @ {Px} (avgEntry={AvgEntry}, stop={Stop}, tp={Tp}, atr={Atr})",
                e.LastQty,
                fillPx,
                Math.Round(weightedEntry, 2),
                Math.Round(_stopPrice, 2),
                Math.Round(_takeProfitPrice, 2),
                Math.Round(_entryAtr, 2));
        }
        else if (e.OrderSide == OrderSide.Sell)
        {
            decimal entryRef = _entryPrice;
            Log.LogInformation("Exited long {Qty} @ {Px} (entry={Entry})", e.LastQty, fillPx, Math.Round(entryRef, 2));
            if (Portfolio.IsFlat(Config.MarketKey))
            {
                _exitPending = false;
                if (entryRef > 0m && fillPx < entryRef)
                {
                    _cooldownUntilBar = _barIndex + Config.CooldownBarsAfterLoss;
                }

                _entryPrice = 0m;
                _filledEntryQty = 0m;
                _filledEntryNotional = 0m;
                _entryAtr = 0m;
                _stopPrice = 0m;
                _takeProfitPrice = 0m;
                _highestCloseSinceEntry = 0m;
                _trailingActive = false;
            }
        }
    }

    protected override void OnOrderRejected(OrderRejected e)
    {
        _entryPending = false;
        _exitPending = false;
    }

    protected override void OnOrderDenied(OrderDenied e)
    {
        _entryPending = false;
        _exitPending = false;
    }

    protected override void OnStop()
    {
        if (_instrument is null)
        {
            return;
        }

        CancelAllOrders(Config.MarketKey);
        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            CloseAllPositions(Config.MarketKey);
        }
    }

    private void ManageOpenLong(decimal close)
    {
        if (_exitPending)
        {
            return;
        }

        if (close > _highestCloseSinceEntry)
        {
            _highestCloseSinceEntry = close;
        }

        decimal initialRisk = Math.Max(_entryPrice * 0.0005m, Config.StopAtrMultiplier * _entryAtr);
        if (!_trailingActive && close >= _entryPrice + Config.TrailActivationR * initialRisk)
        {
            _trailingActive = true;
        }

        if (_trailingActive && _atr.Value > 0m)
        {
            decimal chandelier = _highestCloseSinceEntry - Config.TrailAtrMultiplier * _atr.Value;
            if (chandelier > _stopPrice)
            {
                _stopPrice = chandelier;
            }
        }

        bool hitStop = close <= _stopPrice;
        bool hitTarget = close >= _takeProfitPrice;
        bool lostTrend = _trailingActive && close < _keltner.Middle;

        if (hitStop || hitTarget || lostTrend)
        {
            _exitPending = true;
            CloseAllPositions(Config.MarketKey);
        }
    }

    private decimal ComputeOrderQuantity(decimal close, decimal atr)
    {
        if (_instrument is null || close <= 0m || atr <= 0m)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        decimal freeQuote = account?.BalanceFree(_instrument.QuoteCurrency)?.Amount ?? 0m;
        if (freeQuote <= 0m)
        {
            return 0m;
        }

        decimal stopDistance = Config.StopAtrMultiplier * atr;
        decimal qtyByRisk = (freeQuote * Config.RiskFractionPerTrade) / stopDistance;
        decimal qtyByCap = (freeQuote * Config.MaxNotionalFraction) / close;
        decimal rawQty = Math.Min(qtyByRisk, qtyByCap);

        Quantity rounded = _instrument.MakeQuantity(rawQty, roundDown: true);
        if (rounded.Value <= 0m)
        {
            return 0m;
        }

        if (_instrument.MinQuantity is Quantity minQty && rounded.Value < minQty.Value)
        {
            return 0m;
        }

        return rounded.Value;
    }

    private decimal EstimateEquity(decimal close)
    {
        if (_instrument is null)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        decimal quoteTotal = account?.BalanceTotal(_instrument.QuoteCurrency)?.Amount ?? 0m;
        decimal netBase = Portfolio.NetPosition(Config.MarketKey);
        return quoteTotal + netBase * close;
    }
}
