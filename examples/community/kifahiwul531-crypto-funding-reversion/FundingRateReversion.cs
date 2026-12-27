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

namespace Kifahiwul531.FundingRateReversion;

/// <summary>
/// Perpetual Funding-Rate Extremes Reversion strategy.
/// Fades one-sided leveraged crowding when 8-hour funding reaches a statistical extreme
/// aligned with an ATR-normalized price stretch, an ADX non-runaway regime gate, and an RSI
/// exhaustion candle, while earning positive funding carry and governing risk with ATR stops,
/// breakeven trailing, time stops, post-loss cooldown, and a peak-equity drawdown circuit breaker.
/// </summary>
public sealed class FundingRateReversion : Strategy<FundingRateReversionConfig>
{
    private readonly ExponentialMovingAverage _ema;
    private readonly AverageTrueRange _atr;
    private readonly RelativeStrengthIndex _rsi;
    private readonly AverageDirectionalIndex _adx;
    private readonly RollingFundingWindow _funding;

    private Instrument? _instrument;
    private decimal? _previousClose;
    private decimal _peakEquity;
    private bool _circuitBreakerTripped;
    private int _cooldownRemaining;

    // Active position tracking (all exact decimal)
    private bool _hasActiveTrade;
    private OrderSide _entrySide;
    private decimal _entryPrice;
    private decimal _entryAtr;
    private decimal _stopPrice;
    private bool _breakevenArmed;
    private int _barsHeld;
    private bool _pendingExit;

    public FundingRateReversion(FundingRateReversionConfig config)
        : base(config)
    {
        ValidateConfig(config);
        _ema = new ExponentialMovingAverage(config.EquilibriumEmaPeriod);
        _atr = new AverageTrueRange(config.AtrPeriod);
        _rsi = new RelativeStrengthIndex(config.RsiPeriod);
        _adx = new AverageDirectionalIndex(config.AdxPeriod);
        _funding = new RollingFundingWindow(config.FundingWindow);
    }

    /// <summary>Exposes the current rolling funding z-score for diagnostics and tests.</summary>
    public decimal CurrentFundingZScore => _funding.ZScore;

    /// <summary>Indicates whether the drawdown circuit breaker has halted new entries.</summary>
    public bool IsCircuitBreakerTripped => _circuitBreakerTripped;

    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found in cache; strategy will remain idle.", Config.MarketKey);
            return;
        }

        if (_instrument.InstrumentClass != InstrumentClass.Swap)
        {
            Log.LogWarning("Instrument {MarketKey} is {Class}, not a perpetual Swap; funding settlements will not accrue.", Config.MarketKey, _instrument.InstrumentClass);
        }

        RegisterIndicatorForBars(Config.CandleSeries, _ema);
        RegisterIndicatorForBars(Config.CandleSeries, _atr);
        RegisterIndicatorForBars(Config.CandleSeries, _rsi);
        RegisterIndicatorForBars(Config.CandleSeries, _adx);
        SubscribeBars(Config.CandleSeries);
        SubscribeFundingRates(Config.MarketKey);
    }

    protected override void OnFundingRate(FundingRateUpdate update)
    {
        if (update.MarketKey != Config.MarketKey)
        {
            return;
        }

        _funding.Add(update.Rate);
    }

    protected override void OnBar(Bar bar)
    {
        if (_instrument is null)
        {
            return;
        }

        decimal close = bar.Close.Value;
        decimal open = bar.Open.Value;
        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;
        decimal? prevClose = _previousClose;
        _previousClose = close;

        UpdateEquityGovernor();

        if (_cooldownRemaining > 0 && Portfolio.IsFlat(Config.MarketKey))
        {
            _cooldownRemaining--;
        }

        if (!_ema.IsInitialized || !_atr.IsInitialized || !_rsi.IsInitialized || !_adx.IsInitialized)
        {
            return;
        }

        if (!Portfolio.IsFlat(Config.MarketKey))
        {
            ManageOpenPosition(high, low, close);
            return;
        }

        if (_pendingExit)
        {
            ClearTradeState();
        }

        if (_circuitBreakerTripped || _cooldownRemaining > 0 || !_funding.IsReady || prevClose is null)
        {
            return;
        }

        // Regime gate: do not fade funding extremes during runaway directional breakouts.
        if (_adx.Value > Config.MaxAdxForReversion)
        {
            return;
        }

        decimal atr = _atr.Value;
        if (atr <= 0m)
        {
            return;
        }

        decimal ema = _ema.Value;
        decimal rsi = _rsi.Value;
        decimal fundingRate = _funding.Latest;
        decimal fundingZ = _funding.ZScore;

        // Short setup: crowded longs paying high positive funding + upside stretch + bearish exhaustion bar.
        bool shortSignal =
            fundingZ >= Config.FundingZEntry
            && fundingRate >= Config.MinAbsFundingRate
            && (close - ema) >= Config.StretchAtrMultiple * atr
            && rsi >= Config.ShortRsiThreshold
            && (close < open || close < prevClose.Value);

        // Long setup: crowded shorts paying deep negative funding + downside stretch + bullish exhaustion bar.
        bool longSignal =
            fundingZ <= -Config.FundingZEntry
            && fundingRate <= -Config.MinAbsFundingRate
            && (ema - close) >= Config.StretchAtrMultiple * atr
            && rsi <= Config.LongRsiThreshold
            && (close > open || close > prevClose.Value);

        if (shortSignal)
        {
            TryEnter(OrderSide.Sell, close, atr);
        }
        else if (longSignal)
        {
            TryEnter(OrderSide.Buy, close, atr);
        }
    }

    protected override void OnPositionOpened(PositionOpened e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        _hasActiveTrade = true;
        _entrySide = e.EntrySide == PositionSide.Long ? OrderSide.Buy : OrderSide.Sell;
        _entryPrice = e.AvgPxOpen;
        _entryAtr = _atr.Value > 0m ? _atr.Value : _entryAtr;
        _barsHeld = 0;
        _breakevenArmed = false;
        _pendingExit = false;

        decimal stopDistance = Config.StopAtrMultiple * _entryAtr;
        _stopPrice = _entrySide == OrderSide.Buy
            ? _entryPrice - stopDistance
            : _entryPrice + stopDistance;

        Log.LogInformation(
            "Opened {Side} {Qty} @ {EntryPx} (ATR={Atr}, ADX={Adx:F2}, Stop={Stop}, FundingZ={FundingZ:F2})",
            _entrySide,
            e.Quantity,
            _entryPrice,
            _entryAtr,
            _adx.Value,
            _stopPrice,
            _funding.ZScore);
    }

    protected override void OnPositionClosed(PositionClosed e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        if (e.RealizedPnl.Amount < 0m)
        {
            _cooldownRemaining = Config.CooldownBars;
        }

        Log.LogInformation(
            "Closed {Side} position @ {ClosePx}, RealizedPnl={Pnl}",
            e.EntrySide,
            e.AvgPxClose,
            e.RealizedPnl);

        ClearTradeState();
    }

    protected override void OnReset()
    {
        base.OnReset();
        _ema.Reset();
        _atr.Reset();
        _rsi.Reset();
        _adx.Reset();
        _funding.Reset();
        _previousClose = null;
        _peakEquity = 0m;
        _circuitBreakerTripped = false;
        _cooldownRemaining = 0;
        ClearTradeState();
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

    private void TryEnter(OrderSide side, decimal referencePrice, decimal atr)
    {
        if (_instrument is null || referencePrice <= 0m || atr <= 0m)
        {
            return;
        }

        decimal equity = CurrentEquity();
        if (equity <= 0m)
        {
            return;
        }

        decimal stopDistance = Config.StopAtrMultiple * atr;
        if (stopDistance <= 0m)
        {
            return;
        }

        decimal riskBudget = equity * Config.RiskPerTrade;
        decimal qtyByRisk = riskBudget / stopDistance;
        decimal qtyByNotionalCap = (equity * Config.MaxNotionalFraction) / referencePrice;
        decimal rawQty = Math.Min(qtyByRisk, qtyByNotionalCap);

        Quantity qty = _instrument.MakeQuantity(rawQty);
        if (qty.Value <= 0m)
        {
            return;
        }

        if (_instrument.MinQuantity is { } minQty && qty.Value < minQty.Value)
        {
            return;
        }

        _entryAtr = atr;
        SubmitOrder(OrderFactory.Market(Config.MarketKey, side, qty));
    }

    private void ManageOpenPosition(decimal high, decimal low, decimal close)
    {
        if (!_hasActiveTrade || _pendingExit)
        {
            return;
        }

        _barsHeld++;
        decimal ema = _ema.Value;
        decimal fundingZ = _funding.ZScore;

        if (_entrySide == OrderSide.Buy)
        {
            if (!_breakevenArmed && high >= _entryPrice + (Config.BreakevenAtrMultiple * _entryAtr))
            {
                _stopPrice = _entryPrice;
                _breakevenArmed = true;
            }

            bool hitStop = low <= _stopPrice;
            bool hitTarget = close >= ema || close >= _entryPrice + (Config.ProfitAtrMultiple * _entryAtr);
            bool fundingNormalized = _barsHeld >= Config.MinHoldBars && fundingZ >= -Config.FundingZExit;
            bool hitTimeStop = _barsHeld >= Config.MaxHoldBars;

            if (hitStop || hitTarget || fundingNormalized || hitTimeStop)
            {
                _pendingExit = true;
                CloseAllPositions(Config.MarketKey);
            }
        }
        else
        {
            if (!_breakevenArmed && low <= _entryPrice - (Config.BreakevenAtrMultiple * _entryAtr))
            {
                _stopPrice = _entryPrice;
                _breakevenArmed = true;
            }

            bool hitStop = high >= _stopPrice;
            bool hitTarget = close <= ema || close <= _entryPrice - (Config.ProfitAtrMultiple * _entryAtr);
            bool fundingNormalized = _barsHeld >= Config.MinHoldBars && fundingZ <= Config.FundingZExit;
            bool hitTimeStop = _barsHeld >= Config.MaxHoldBars;

            if (hitStop || hitTarget || fundingNormalized || hitTimeStop)
            {
                _pendingExit = true;
                CloseAllPositions(Config.MarketKey);
            }
        }
    }

    private void UpdateEquityGovernor()
    {
        decimal equity = CurrentEquity();
        if (equity <= 0m)
        {
            return;
        }

        if (equity > _peakEquity)
        {
            _peakEquity = equity;
        }

        if (_peakEquity > 0m)
        {
            decimal drawdown = (_peakEquity - equity) / _peakEquity;
            if (drawdown >= Config.MaxDrawdownFraction && !_circuitBreakerTripped)
            {
                _circuitBreakerTripped = true;
                Log.LogWarning("Drawdown circuit breaker tripped at {Drawdown:P2} (equity={Equity}, peak={Peak}).", drawdown, equity, _peakEquity);
            }
        }
    }

    private decimal CurrentEquity()
    {
        if (_instrument is null)
        {
            return 0m;
        }

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        if (account is null)
        {
            return 0m;
        }

        Money? total = account.BalanceTotal(_instrument.SettlementCurrency);
        decimal balance = total?.Amount ?? 0m;
        decimal unrealized = Portfolio.UnrealizedPnl(Config.MarketKey)?.Amount ?? 0m;
        return balance + unrealized;
    }

    private void ClearTradeState()
    {
        _hasActiveTrade = false;
        _entryPrice = 0m;
        _entryAtr = 0m;
        _stopPrice = 0m;
        _breakevenArmed = false;
        _barsHeld = 0;
        _pendingExit = false;
    }

    private static void ValidateConfig(FundingRateReversionConfig config)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(config.FundingWindow, 2, nameof(config.FundingWindow));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.FundingZEntry, 0m, nameof(config.FundingZEntry));
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MinAbsFundingRate, 0m, nameof(config.MinAbsFundingRate));
        ArgumentOutOfRangeException.ThrowIfLessThan(config.EquilibriumEmaPeriod, 2, nameof(config.EquilibriumEmaPeriod));
        ArgumentOutOfRangeException.ThrowIfLessThan(config.AtrPeriod, 2, nameof(config.AtrPeriod));
        ArgumentOutOfRangeException.ThrowIfLessThan(config.RsiPeriod, 2, nameof(config.RsiPeriod));
        ArgumentOutOfRangeException.ThrowIfLessThan(config.AdxPeriod, 2, nameof(config.AdxPeriod));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxAdxForReversion, 0m, nameof(config.MaxAdxForReversion));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.StopAtrMultiple, 0m, nameof(config.StopAtrMultiple));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.ProfitAtrMultiple, 0m, nameof(config.ProfitAtrMultiple));
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MinHoldBars, 1, nameof(config.MinHoldBars));
        ArgumentOutOfRangeException.ThrowIfLessThan(config.MaxHoldBars, config.MinHoldBars, nameof(config.MaxHoldBars));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.RiskPerTrade, 0m, nameof(config.RiskPerTrade));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxNotionalFraction, 0m, nameof(config.MaxNotionalFraction));
        ArgumentOutOfRangeException.ThrowIfLessThan(config.CooldownBars, 0, nameof(config.CooldownBars));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(config.MaxDrawdownFraction, 0m, nameof(config.MaxDrawdownFraction));
    }
}
