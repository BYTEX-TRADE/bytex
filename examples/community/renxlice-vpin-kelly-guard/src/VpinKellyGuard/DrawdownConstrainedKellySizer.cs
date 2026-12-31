using System.Globalization;

namespace Renxlice.VpinKellyGuard;

/// <summary>
/// Pure fixed-point Bayesian-prior Fractional Kelly position sizer coupled with an
/// equity drawdown throttle and consecutive-loss cooldown circuit breaker.
/// </summary>
public sealed class DrawdownConstrainedKellySizer
{
    private readonly decimal _kellyFraction;
    private readonly decimal _minRiskFraction;
    private readonly decimal _maxRiskFraction;
    private readonly decimal _priorWinRate;
    private readonly decimal _priorPayoffRatio;
    private readonly decimal _priorWeight;
    private readonly decimal _drawdownThrottleCap;
    private readonly decimal _drawdownMinScale;
    private readonly decimal _hardMaxDrawdown;
    private readonly int _maxConsecutiveLosses;
    private readonly int _cooldownBars;

    private readonly decimal[] _tradePnls;
    private int _writeIndex;
    private int _tradeCount;

    private decimal _peakEquity;

    public DrawdownConstrainedKellySizer(
        int windowTrades = 30,
        decimal kellyFraction = 0.25m,
        decimal minRiskFraction = 0.0025m,
        decimal maxRiskFraction = 0.0150m,
        decimal priorWinRate = 0.50m,
        decimal priorPayoffRatio = 1.25m,
        decimal priorWeight = 10m,
        decimal drawdownThrottleCap = 0.08m,
        decimal drawdownMinScale = 0.25m,
        decimal hardMaxDrawdown = 0.15m,
        int maxConsecutiveLosses = 3,
        int cooldownBars = 16)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(windowTrades, 2);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(kellyFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThan(minRiskFraction, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxRiskFraction, minRiskFraction);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(priorWinRate, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(priorWinRate, 1m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(priorPayoffRatio, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(priorWeight, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(drawdownThrottleCap, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(drawdownMinScale, 0m);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(drawdownMinScale, 1m);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(hardMaxDrawdown, 0m);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConsecutiveLosses, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(cooldownBars);

        _tradePnls = new decimal[windowTrades];
        _kellyFraction = kellyFraction;
        _minRiskFraction = minRiskFraction;
        _maxRiskFraction = maxRiskFraction;
        _priorWinRate = priorWinRate;
        _priorPayoffRatio = priorPayoffRatio;
        _priorWeight = priorWeight;
        _drawdownThrottleCap = drawdownThrottleCap;
        _drawdownMinScale = drawdownMinScale;
        _hardMaxDrawdown = hardMaxDrawdown;
        _maxConsecutiveLosses = maxConsecutiveLosses;
        _cooldownBars = cooldownBars;
    }

    public decimal PeakEquity => _peakEquity;

    public decimal CurrentDrawdown { get; private set; }

    public int ConsecutiveLosses { get; private set; }

    public int CooldownBarsRemaining { get; private set; }

    public bool IsHaltedByDrawdown { get; private set; }

    public int RecordedTrades => _tradeCount;

    public long CooldownBlockedCount { get; private set; }

    public long DrawdownHaltBlockedCount { get; private set; }

    public void UpdateEquity(decimal currentEquity)
    {
        if (currentEquity <= 0m)
        {
            if (_peakEquity > 0m)
            {
                CurrentDrawdown = 1m;
                IsHaltedByDrawdown = true;
            }

            return;
        }

        if (currentEquity > _peakEquity)
        {
            _peakEquity = currentEquity;
        }

        CurrentDrawdown = _peakEquity > 0m
            ? DecimalMath.Clamp((_peakEquity - currentEquity) / _peakEquity, 0m, 1m)
            : 0m;

        if (CurrentDrawdown >= _hardMaxDrawdown)
        {
            IsHaltedByDrawdown = true;
        }
    }

    public void RecordClosedTrade(decimal realizedPnl)
    {
        _tradePnls[_writeIndex] = realizedPnl;
        _writeIndex = (_writeIndex + 1) % _tradePnls.Length;
        if (_tradeCount < _tradePnls.Length)
        {
            _tradeCount++;
        }

        if (realizedPnl < 0m)
        {
            ConsecutiveLosses++;
            if (ConsecutiveLosses >= _maxConsecutiveLosses && _cooldownBars > 0)
            {
                CooldownBarsRemaining = _cooldownBars;
            }
        }
        else if (realizedPnl > 0m)
        {
            ConsecutiveLosses = 0;
        }
    }

    public void OnBarTick()
    {
        if (CooldownBarsRemaining > 0)
        {
            CooldownBarsRemaining--;
        }
    }

    /// <summary>
    /// Computes the posterior full Kelly fraction <c>f* = p - (1 - p) / b</c> using Bayesian shrinkage
    /// toward the configured prior so cold-start sizing remains smooth and bounded.
    /// </summary>
    public decimal ComputeFullKelly()
    {
        int wins = 0;
        int losses = 0;
        decimal winSum = 0m;
        decimal lossSum = 0m;

        for (int i = 0; i < _tradeCount; i++)
        {
            decimal pnl = _tradePnls[i];
            if (pnl > 0m)
            {
                wins++;
                winSum += pnl;
            }
            else if (pnl < 0m)
            {
                losses++;
                lossSum += -pnl;
            }
        }

        decimal total = wins + losses;
        decimal posteriorWinRate = ((_priorWeight * _priorWinRate) + wins) / (_priorWeight + total);

        decimal posteriorPayoff;
        if (wins > 0 && losses > 0)
        {
            decimal empiricalPayoff = (winSum / wins) / (lossSum / losses);
            decimal empWeight = Math.Min(wins, losses);
            posteriorPayoff = ((_priorWeight * _priorPayoffRatio) + (empWeight * empiricalPayoff)) / (_priorWeight + empWeight);
        }
        else
        {
            posteriorPayoff = _priorPayoffRatio;
        }

        if (posteriorPayoff <= 0m)
        {
            return 0m;
        }

        return posteriorWinRate - ((1m - posteriorWinRate) / posteriorPayoff);
    }

    /// <summary>
    /// Computes the linear drawdown scaling multiplier in [<see cref="_drawdownMinScale"/>, 1].
    /// </summary>
    public decimal ComputeDrawdownScale()
    {
        if (CurrentDrawdown <= 0m)
        {
            return 1m;
        }

        if (CurrentDrawdown >= _drawdownThrottleCap)
        {
            return _drawdownMinScale;
        }

        decimal ratio = CurrentDrawdown / _drawdownThrottleCap;
        return 1m - (ratio * (1m - _drawdownMinScale));
    }

    /// <summary>
    /// Computes the effective risk fraction of equity for the next trade, or <c>0</c> if blocked by
    /// the drawdown halt or loss-streak cooldown.
    /// </summary>
    public decimal ComputeEffectiveRiskFraction(bool enableKelly, bool enableDrawdownGovernor, decimal fixedRiskFraction)
    {
        if (enableDrawdownGovernor)
        {
            if (IsHaltedByDrawdown)
            {
                DrawdownHaltBlockedCount++;
                return 0m;
            }

            if (CooldownBarsRemaining > 0)
            {
                CooldownBlockedCount++;
                return 0m;
            }
        }

        decimal baseRisk;
        if (enableKelly)
        {
            decimal fullKelly = ComputeFullKelly();
            decimal fractional = fullKelly > 0m ? fullKelly * _kellyFraction : _minRiskFraction;
            baseRisk = DecimalMath.Clamp(fractional, _minRiskFraction, _maxRiskFraction);
        }
        else
        {
            baseRisk = fixedRiskFraction;
        }

        if (!enableDrawdownGovernor)
        {
            return baseRisk;
        }

        return baseRisk * ComputeDrawdownScale();
    }

    /// <summary>
    /// Converts risk budget into volatility-normalized base quantity capped by free quote balance.
    /// </summary>
    public decimal ComputeOrderQuantity(
        decimal freeQuoteBalance,
        decimal totalEquity,
        decimal entryPrice,
        decimal stopDistance,
        decimal maxNotionalFraction,
        bool enableKelly,
        bool enableDrawdownGovernor,
        decimal fixedRiskFraction)
    {
        if (freeQuoteBalance <= 0m || totalEquity <= 0m || entryPrice <= 0m || stopDistance <= 0m)
        {
            return 0m;
        }

        decimal effectiveRisk = ComputeEffectiveRiskFraction(enableKelly, enableDrawdownGovernor, fixedRiskFraction);
        if (effectiveRisk <= 0m)
        {
            return 0m;
        }

        decimal riskBudget = totalEquity * effectiveRisk;
        decimal riskSizedQty = riskBudget / stopDistance;

        // Reserve a small fee buffer (0.25%) so cash accounts never fail insufficient-balance checks on taker fees.
        decimal maxSpend = Math.Min(freeQuoteBalance * 0.9975m, totalEquity * maxNotionalFraction);
        decimal notionalCappedQty = maxSpend / entryPrice;

        return Math.Min(riskSizedQty, notionalCappedQty);
    }

    public void Reset()
    {
        Array.Clear(_tradePnls);
        _writeIndex = 0;
        _tradeCount = 0;
        _peakEquity = 0m;
        CurrentDrawdown = 0m;
        ConsecutiveLosses = 0;
        CooldownBarsRemaining = 0;
        IsHaltedByDrawdown = false;
        CooldownBlockedCount = 0;
        DrawdownHaltBlockedCount = 0;
    }

    public string FormatStatus() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"FullKelly={ComputeFullKelly():F4} DD={CurrentDrawdown:P2} Scale={ComputeDrawdownScale():F3} Streak={ConsecutiveLosses} Cooldown={CooldownBarsRemaining}");
}
