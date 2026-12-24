using Bytex.Core.Model;
using Bytex.Core.Model.Accounts;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Events;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;
using Bytex.Core.Trading;
using Microsoft.Extensions.Logging;

namespace Keyforse.HurstParkinsonRegime;

/// <summary>
/// Long-only regime-adaptive strategy that classifies market persistence via Lo-MacKinlay
/// Variance Ratio (implied Hurst exponent) and switches cleanly between trend-following
/// momentum and anti-persistent mean-reversion, with a no-trade random-walk buffer and
/// Parkinson range-volatility position sizing and risk management.
/// </summary>
public sealed class HurstParkinsonRegimeStrategy : Strategy<HurstParkinsonRegimeConfig>
{
    private readonly HurstParkinsonEstimator _estimator;
    private readonly double _sqrtQ;
    private Instrument? _instrument;

    // Open position state.
    private bool _inPosition;
    private bool _entryPending;
    private bool _exitPending;
    private MarketRegime _entryRegime = MarketRegime.RandomWalk;
    private decimal _entryPrice;
    private decimal _initialRiskDist;
    private decimal _activeStopPrice;
    private decimal _takeProfitPrice;
    private bool _breakevenReached;
    private int _barsHeld;
    private int _cooldownRemaining;

    // Daily drawdown guard state.
    private DateOnly _currentUtcDay;
    private decimal _dayStartEquity;
    private bool _dayEquityInitialized;
    private bool _dailyHalted;

    /// <summary>
    /// Initializes a new <see cref="HurstParkinsonRegimeStrategy"/> after validating its configuration.
    /// </summary>
    public HurstParkinsonRegimeStrategy(HurstParkinsonRegimeConfig config)
        : base(config)
    {
        ArgumentNullException.ThrowIfNull(config);
        IReadOnlyList<string> errors = config.Validate();
        if (errors.Count > 0)
        {
            throw new ArgumentException($"Invalid HurstParkinsonRegimeConfig: {string.Join("; ", errors)}", nameof(config));
        }

        _estimator = new HurstParkinsonEstimator(
            config.VarianceWindow,
            config.VarianceLagQ,
            config.ParkinsonPeriod,
            config.TrendVrThreshold,
            config.RevertVrThreshold);
        _sqrtQ = Math.Sqrt(config.VarianceLagQ);
    }

    /// <inheritdoc />
    protected override void OnStart()
    {
        _instrument = Cache.Instrument(Config.MarketKey);
        if (_instrument is null)
        {
            Log.LogError("Instrument {MarketKey} not found. Strategy will remain idle.", Config.MarketKey);
            return;
        }

        SubscribeBars(Config.CandleSeries);
    }

    /// <inheritdoc />
    protected override void OnBar(Bar bar)
    {
        if (_instrument is null || bar.IsRevision)
        {
            return;
        }

        double open = (double)bar.Open.Value;
        double high = (double)bar.High.Value;
        double low = (double)bar.Low.Value;
        double close = (double)bar.Close.Value;

        if (!_estimator.Update(open, high, low, close))
        {
            return;
        }

        UpdateDailyDrawdownGuard(bar.EventTime, bar.Close.Value);

        if (!_estimator.IsWarmedUp)
        {
            return;
        }

        if (_inPosition && !_exitPending)
        {
            _barsHeld++;
            ManageOpenPosition(bar);
            return;
        }

        if (_entryPending || _exitPending || !Portfolio.IsFlat(Config.MarketKey))
        {
            return;
        }

        if (_cooldownRemaining > 0)
        {
            _cooldownRemaining--;
            return;
        }

        if (_dailyHalted)
        {
            return;
        }

        MarketRegime? signalRegime = EvaluateEntrySignal(open, close);
        if (signalRegime is not null)
        {
            decimal qty = ComputeOrderQuantity(bar.Close.Value);
            if (qty > 0m)
            {
                _entryPending = true;
                _entryRegime = signalRegime.Value;
                SubmitOrder(OrderFactory.Market(Config.MarketKey, OrderSide.Buy, _instrument.MakeQuantity(qty)));
            }
        }
    }

    /// <inheritdoc />
    protected override void OnOrderFilled(OrderFilled e)
    {
        if (e.MarketKey != Config.MarketKey)
        {
            return;
        }

        if (e.OrderSide == OrderSide.Buy && Portfolio.IsNetLong(Config.MarketKey))
        {
            _entryPending = false;
            _exitPending = false;
            _inPosition = true;
            _barsHeld = 0;
            _breakevenReached = false;
            _entryPrice = e.LastPx.Value;

            decimal sigma = Math.Max((decimal)_estimator.ParkinsonSigma, 0.0005m);
            _initialRiskDist = Math.Max(_entryPrice * sigma * Config.StopParkinsonMult, _instrument?.PriceIncrement.Value ?? 0.01m);
            _activeStopPrice = Math.Max(_entryPrice - _initialRiskDist, _instrument?.PriceIncrement.Value ?? 0.01m);
            _takeProfitPrice = Config.TakeProfitR > 0m ? _entryPrice + (_initialRiskDist * Config.TakeProfitR) : 0m;
        }
        else if (e.OrderSide == OrderSide.Sell && Portfolio.IsFlat(Config.MarketKey))
        {
            ResetPositionState();
            _cooldownRemaining = Config.CooldownBars;
        }
    }

    /// <inheritdoc />
    protected override void OnOrderRejected(OrderRejected e)
    {
        if (e.MarketKey == Config.MarketKey)
        {
            _entryPending = false;
            _exitPending = false;
        }
    }

    /// <inheritdoc />
    protected override void OnOrderDenied(OrderDenied e)
    {
        if (e.MarketKey == Config.MarketKey)
        {
            _entryPending = false;
            _exitPending = false;
        }
    }

    /// <inheritdoc />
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

        ResetPositionState();
    }

    private MarketRegime? EvaluateEntrySignal(double open, double close)
    {
        if (_estimator.ParkinsonSigma <= 1e-8)
        {
            return null;
        }

        double qSigma = _estimator.ParkinsonSigma * _sqrtQ;

        if (_estimator.Regime == MarketRegime.Trending)
        {
            if (_estimator.QBarLogReturn >= Config.TrendMomentumMult * qSigma
                && close > _estimator.RollingMean
                && _estimator.CloseLocationValue >= Config.MinCloseLocation)
            {
                return MarketRegime.Trending;
            }
        }
        else if (_estimator.Regime == MarketRegime.MeanReverting)
        {
            if (_estimator.MeanStretchZ <= -Config.RevertStretchMult
                && (close >= open || _estimator.CloseLocationValue >= Config.MinCloseLocation))
            {
                return MarketRegime.MeanReverting;
            }
        }

        return null;
    }

    private void ManageOpenPosition(Bar bar)
    {
        decimal high = bar.High.Value;
        decimal low = bar.Low.Value;
        decimal close = bar.Close.Value;

        // 1. Stop-loss / trailing-stop check (conservative: evaluated first).
        if (low <= _activeStopPrice)
        {
            TriggerExit();
            return;
        }

        // 2. Fixed R-multiple take-profit cap.
        if (_takeProfitPrice > 0m && high >= _takeProfitPrice)
        {
            TriggerExit();
            return;
        }

        // 3. Regime-specific exit logic.
        if (_entryRegime == MarketRegime.MeanReverting)
        {
            // Take profit once price reverts back to or above the rolling mean.
            if (_estimator.RollingMean > 0.0 && close >= (decimal)_estimator.RollingMean)
            {
                TriggerExit();
                return;
            }
        }
        else if (_entryRegime == MarketRegime.Trending)
        {
            // Breakeven lock-in and Parkinson-scaled trailing stop.
            if (!_breakevenReached && Config.BreakevenR > 0m && high >= _entryPrice + (_initialRiskDist * Config.BreakevenR))
            {
                _breakevenReached = true;
                if (_entryPrice > _activeStopPrice)
                {
                    _activeStopPrice = _entryPrice;
                }
            }

            if (_breakevenReached)
            {
                decimal sigma = Math.Max((decimal)_estimator.ParkinsonSigma, 0.0005m);
                decimal trailCandidate = close - (close * sigma * Config.TrailParkinsonMult);
                if (trailCandidate > _activeStopPrice)
                {
                    _activeStopPrice = trailCandidate;
                }
            }

            // Exit if persistence collapses into anti-persistent mean-reversion while momentum turned negative.
            if (_estimator.Regime == MarketRegime.MeanReverting && _estimator.QBarLogReturn < 0.0)
            {
                TriggerExit();
                return;
            }
        }

        // 4. Time stop.
        if (_barsHeld >= Config.MaxHoldBars)
        {
            TriggerExit();
        }
    }

    private void TriggerExit()
    {
        _exitPending = true;
        CloseAllPositions(Config.MarketKey);
    }

    private void ResetPositionState()
    {
        _inPosition = false;
        _entryPending = false;
        _exitPending = false;
        _entryRegime = MarketRegime.RandomWalk;
        _entryPrice = 0m;
        _initialRiskDist = 0m;
        _activeStopPrice = 0m;
        _takeProfitPrice = 0m;
        _breakevenReached = false;
        _barsHeld = 0;
    }

    private decimal ComputeOrderQuantity(decimal closePrice)
    {
        if (_instrument is null || closePrice <= 0m)
        {
            return 0m;
        }

        decimal equity = EstimateMarkToMarketEquity(closePrice);
        decimal sigma = Math.Max((decimal)_estimator.ParkinsonSigma, 0.0005m);
        decimal stopDistance = closePrice * sigma * Config.StopParkinsonMult;
        if (stopDistance <= 0m || equity <= 0m)
        {
            return Config.MinOrderQty;
        }

        decimal rawQty = (equity * Config.RiskFraction) / stopDistance;
        decimal clamped = Math.Clamp(rawQty, Config.MinOrderQty, Config.MaxOrderQty);

        Account? account = Portfolio.Account(Config.MarketKey.Venue);
        decimal? freeQuote = account?.BalanceFree(_instrument.QuoteCurrency)?.Amount;
        if (freeQuote is > 0m)
        {
            decimal affordable = (freeQuote.Value * 0.99m) / closePrice;
            clamped = Math.Min(clamped, affordable);
        }

        decimal step = _instrument.SizeIncrement.Value;
        if (step > 0m)
        {
            clamped = Math.Floor(clamped / step) * step;
        }

        return clamped >= Config.MinOrderQty ? clamped : 0m;
    }

    private void UpdateDailyDrawdownGuard(UnixNanos eventTime, decimal closePrice)
    {
        DateOnly utcDay = DateOnly.FromDateTime(eventTime.ToDateTimeOffset().UtcDateTime);
        decimal equity = EstimateMarkToMarketEquity(closePrice);
        if (equity <= 0m)
        {
            return;
        }

        if (!_dayEquityInitialized || utcDay != _currentUtcDay)
        {
            _currentUtcDay = utcDay;
            _dayStartEquity = equity;
            _dayEquityInitialized = true;
            _dailyHalted = false;
            return;
        }

        if (_dayStartEquity > 0m)
        {
            decimal drawdown = (_dayStartEquity - equity) / _dayStartEquity;
            if (drawdown >= Config.MaxDailyLossFraction)
            {
                _dailyHalted = true;
            }
        }
    }

    private decimal EstimateMarkToMarketEquity(decimal closePrice)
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

        decimal quoteTotal = account.BalanceTotal(_instrument.QuoteCurrency)?.Amount ?? 0m;
        decimal baseTotal = _instrument.BaseCurrency is not null
            ? (account.BalanceTotal(_instrument.BaseCurrency)?.Amount ?? 0m)
            : 0m;
        return quoteTotal + (baseTotal * closePrice);
    }
}
