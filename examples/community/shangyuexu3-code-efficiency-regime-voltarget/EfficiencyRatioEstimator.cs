using Bytex.Core.Model.Data;
using Bytex.Indicators;

namespace Shangyuexu3.EfficiencyRegime;

/// <summary>
/// Pure-decimal Kaufman Efficiency Ratio (ER) indicator measuring directional
/// efficiency in [0, 1] over a rolling window of <c>period</c> price changes:
/// <c>ER = |Close[t] - Close[t - period]| / Sum(|Close[i] - Close[i - 1]|)</c>.
/// </summary>
public sealed class EfficiencyRatioIndicator : Indicator
{
    private readonly int _period;
    private readonly decimal[] _ring;
    private int _head;
    private int _count;

    public EfficiencyRatioIndicator(int period = 14)
        : base($"ER({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        _period = period;
        _ring = new decimal[period + 1];
    }

    public int Period => _period;

    /// <summary>Latest efficiency ratio in [0, 1]. Flat path returns 0.</summary>
    public decimal Value { get; private set; }

    /// <summary>Signed net price change over the full window.</summary>
    public decimal NetChange { get; private set; }

    public override void Update(Bar bar) => UpdateRaw(bar.Close.Value);

    public override void UpdateRaw(decimal value)
    {
        _ring[_head] = value;
        _head = (_head + 1) % _ring.Length;
        if (_count < _ring.Length)
        {
            _count++;
        }

        HasInputs = true;
        if (_count < _ring.Length)
        {
            return;
        }

        // Oldest element is now at _head; newest is at (_head - 1 + len) % len.
        int len = _ring.Length;
        decimal oldest = _ring[_head];
        decimal newest = _ring[(_head + len - 1) % len];
        NetChange = newest - oldest;

        decimal volatilitySum = 0m;
        decimal prev = oldest;
        for (int step = 1; step < len; step++)
        {
            decimal curr = _ring[(_head + step) % len];
            volatilitySum += Math.Abs(curr - prev);
            prev = curr;
        }

        Value = volatilitySum == 0m ? 0m : Math.Clamp(Math.Abs(NetChange) / volatilitySum, 0m, 1m);
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        Array.Clear(_ring);
        _head = 0;
        _count = 0;
        Value = 0m;
        NetChange = 0m;
    }
}

/// <summary>
/// Pure-decimal risk sizing and drawdown-throttle helpers isolated for unit testing.
/// </summary>
public static class RiskMath
{
    /// <summary>
    /// Computes a linear risk multiplier in [<paramref name="minScale"/>, 1] as
    /// current drawdown advances from <paramref name="startDdPct"/> to <paramref name="hardStopDdPct"/>.
    /// Returns 0 when drawdown meets or exceeds <paramref name="hardStopDdPct"/>.
    /// </summary>
    public static decimal ComputeDrawdownScale(
        decimal highWaterMark,
        decimal currentEquity,
        decimal startDdPct,
        decimal hardStopDdPct,
        decimal minScale)
    {
        if (highWaterMark <= 0m || currentEquity >= highWaterMark)
        {
            return 1m;
        }

        decimal ddPct = (highWaterMark - currentEquity) / highWaterMark * 100m;
        if (ddPct <= startDdPct)
        {
            return 1m;
        }

        if (ddPct >= hardStopDdPct || hardStopDdPct <= startDdPct)
        {
            return 0m;
        }

        decimal progress = (ddPct - startDdPct) / (hardStopDdPct - startDdPct);
        return Math.Clamp(1m - progress * (1m - minScale), minScale, 1m);
    }

    /// <summary>
    /// Computes volatility-targeted base quantity subject to risk budget,
    /// max-balance notional ceiling, and drawdown scaling.
    /// </summary>
    public static decimal ComputeOrderQuantity(
        decimal freeQuote,
        decimal entryPrice,
        decimal stopDistance,
        decimal riskPct,
        decimal maxBalancePct,
        decimal drawdownScale)
    {
        if (freeQuote <= 0m || entryPrice <= 0m || stopDistance <= 0m || riskPct <= 0m || maxBalancePct <= 0m || drawdownScale <= 0m)
        {
            return 0m;
        }

        decimal riskBudget = freeQuote * (riskPct / 100m) * drawdownScale;
        decimal qtyByRisk = riskBudget / stopDistance;

        decimal maxNotional = freeQuote * (maxBalancePct / 100m) * drawdownScale;
        decimal qtyByCap = maxNotional / entryPrice;

        return Math.Min(qtyByRisk, qtyByCap);
    }
}
