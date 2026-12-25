using System.Globalization;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Bytex.Community.BasisFundingRegime;

public enum PortfolioRiskState
{
    Normal,
    SoftDrawdownThrottle,
    DeepDrawdownThrottle,
    HaltedDailyLoss,
}

/// <summary>
/// Portfolio-level fixed-point decimal risk governor handling inverse-volatility sizing,
/// per-asset and gross exposure caps, progressive drawdown throttling, UTC daily loss pauses, and post-stop cooldowns.
/// </summary>
public sealed class PortfolioRiskGovernor
{
    private readonly BasisFundingRegimeConfig _config;
    private readonly Dictionary<MarketKey, UnixNanos> _cooldownUntil = new();

    private decimal _peakEquity;
    private decimal _dayStartEquity;
    private DateOnly _currentUtcDay;
    private bool _hasEquitySample;

    public PortfolioRiskGovernor(BasisFundingRegimeConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
    }

    public decimal PeakEquity => _peakEquity;

    public decimal CurrentDrawdownFraction { get; private set; }

    public decimal CurrentDailyLossFraction { get; private set; }

    public PortfolioRiskState State { get; private set; } = PortfolioRiskState.Normal;

    public decimal RiskThrottleScale => State switch
    {
        PortfolioRiskState.Normal => 1.0m,
        PortfolioRiskState.SoftDrawdownThrottle => 0.65m,
        PortfolioRiskState.DeepDrawdownThrottle => 0.40m,
        PortfolioRiskState.HaltedDailyLoss => 0m,
        _ => 0m,
    };

    public PortfolioRiskState UpdateEquity(UnixNanos timestamp, decimal currentEquity)
    {
        if (currentEquity <= 0m)
        {
            State = PortfolioRiskState.HaltedDailyLoss;
            CurrentDrawdownFraction = 1m;
            return State;
        }

        DateOnly utcDay = DateOnly.FromDateTime(timestamp.ToDateTimeOffset().UtcDateTime);
        if (!_hasEquitySample)
        {
            _hasEquitySample = true;
            _peakEquity = currentEquity;
            _dayStartEquity = currentEquity;
            _currentUtcDay = utcDay;
        }
        else
        {
            if (currentEquity > _peakEquity)
            {
                _peakEquity = currentEquity;
            }

            if (utcDay != _currentUtcDay)
            {
                _currentUtcDay = utcDay;
                _dayStartEquity = currentEquity;
            }
        }

        CurrentDrawdownFraction = _peakEquity > 0m ? Math.Max(0m, (_peakEquity - currentEquity) / _peakEquity) : 0m;
        CurrentDailyLossFraction = _dayStartEquity > 0m ? Math.Max(0m, (_dayStartEquity - currentEquity) / _dayStartEquity) : 0m;

        if (CurrentDailyLossFraction >= _config.DailyLossLimitFraction)
        {
            State = PortfolioRiskState.HaltedDailyLoss;
        }
        else if (CurrentDrawdownFraction >= _config.DeepDrawdownFraction)
        {
            State = PortfolioRiskState.DeepDrawdownThrottle;
        }
        else if (CurrentDrawdownFraction >= _config.SoftDrawdownFraction)
        {
            State = PortfolioRiskState.SoftDrawdownThrottle;
        }
        else
        {
            State = PortfolioRiskState.Normal;
        }

        return State;
    }

    public bool CanOpenNewPosition(MarketKey marketKey, UnixNanos timestamp, int currentOpenPositions)
    {
        if (State == PortfolioRiskState.HaltedDailyLoss)
        {
            return false;
        }

        if (currentOpenPositions >= _config.MaxConcurrentPositions)
        {
            return false;
        }

        if (_cooldownUntil.TryGetValue(marketKey, out UnixNanos until) && timestamp < until)
        {
            return false;
        }

        return true;
    }

    public void RecordStopOut(MarketKey marketKey, UnixNanos timestamp)
    {
        if (_config.StopOutCooldownHours <= 0)
        {
            return;
        }

        long cooldownNanos = _config.StopOutCooldownHours * UnixNanos.NanosPerHour;
        _cooldownUntil[marketKey] = new UnixNanos(timestamp.Value + cooldownNanos);
    }

    public Quantity? CalculateOrderQuantity(
        Instrument instrument,
        decimal entryPrice,
        decimal stopDistance,
        decimal currentEquity,
        decimal currentPortfolioGrossNotional,
        decimal convictionScale = 1m)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        if (entryPrice <= 0m || stopDistance <= 0m || currentEquity <= 0m || convictionScale <= 0m)
        {
            return null;
        }

        decimal stateScale = RiskThrottleScale;
        if (stateScale <= 0m)
        {
            return null;
        }

        decimal effectiveRiskFraction = _config.RiskPerTradeFraction * convictionScale * stateScale;
        decimal riskBudget = currentEquity * effectiveRiskFraction;
        decimal multiplier = instrument.Multiplier.Value > 0m ? instrument.Multiplier.Value : 1m;

        decimal rawQty = riskBudget / (stopDistance * multiplier);

        // Enforce both per-asset and portfolio-wide gross exposure ceilings (scaled cleanly by drawdown throttle).
        decimal maxAssetNotional = currentEquity * _config.MaxAssetExposureFraction * stateScale;
        decimal remainingPortfolioNotional = Math.Max(
            0m,
            currentEquity * _config.MaxPortfolioGrossExposureFraction * stateScale - Math.Max(0m, currentPortfolioGrossNotional));
        decimal allowedNotional = Math.Min(maxAssetNotional, remainingPortfolioNotional);
        if (allowedNotional <= 0m)
        {
            return null;
        }

        decimal maxQtyByNotional = allowedNotional / (entryPrice * multiplier);
        decimal targetQty = Math.Min(rawQty, maxQtyByNotional);

        decimal step = instrument.SizeIncrement.Value;
        decimal floored = DecimalMath.FloorToStep(targetQty, step);
        if (floored <= 0m)
        {
            return null;
        }

        if (instrument.MaxQuantity is { } maxQty && floored > maxQty.Value)
        {
            floored = DecimalMath.FloorToStep(maxQty.Value, step);
        }

        if (instrument.MinQuantity is { } minQty && floored < minQty.Value)
        {
            return null;
        }

        decimal notional = floored * entryPrice * multiplier;
        if (instrument.MinNotional is { } minNotional && notional < minNotional.Amount)
        {
            return null;
        }

        return instrument.MakeQuantity(floored);
    }

    public string FormatStatus() => string.Create(
        CultureInfo.InvariantCulture,
        $"state={State} scale={RiskThrottleScale:F2} peak={_peakEquity:F2} dd={CurrentDrawdownFraction * 100m:F2}% dailyLoss={CurrentDailyLossFraction * 100m:F2}%");

    public void Reset()
    {
        _cooldownUntil.Clear();
        _peakEquity = 0m;
        _dayStartEquity = 0m;
        _currentUtcDay = default;
        _hasEquitySample = false;
        CurrentDrawdownFraction = 0m;
        CurrentDailyLossFraction = 0m;
        State = PortfolioRiskState.Normal;
    }
}
