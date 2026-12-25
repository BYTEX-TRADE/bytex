using Bytex.Core.Model.Identifiers;

namespace Newgodev.Strategies.TrendQualityVolParity;

public readonly record struct AssetSignalSnapshot(
    MarketKey MarketKey,
    bool IsReady,
    bool IsCurrentlyHeld,
    bool InCooldown,
    decimal Close,
    decimal FastEma,
    decimal SlowEma,
    decimal Atr,
    decimal EfficiencyRatio,
    decimal MomentumReturn);

public readonly record struct DrawdownBrakeResult(
    decimal HighWaterMark,
    decimal Drawdown,
    bool DefensiveMode,
    decimal ExposureScale);

/// <summary>
/// Pure decimal quantitative math for multi-asset trend-quality ranking with entry/hold
/// hysteresis, inverse-volatility risk parity allocation, deadlock-free drawdown throttling,
/// and monotonic Chandelier trailing stops.
/// </summary>
public static class PortfolioMath
{
    /// <summary>
    /// Computes Kaufman's path efficiency ratio in [0, 1] over an ordered close window.
    /// Returns 0 when the path is flat or has fewer than two observations.
    /// </summary>
    public static decimal ComputeEfficiencyRatio(IReadOnlyList<decimal> closes)
    {
        ArgumentNullException.ThrowIfNull(closes);
        if (closes.Count < 2)
        {
            return 0m;
        }

        decimal netMove = Math.Abs(closes[^1] - closes[0]);
        decimal pathLength = 0m;
        for (int i = 1; i < closes.Count; i++)
        {
            pathLength += Math.Abs(closes[i] - closes[i - 1]);
        }

        if (pathLength <= 0m)
        {
            return 0m;
        }

        decimal ratio = netMove / pathLength;
        return ratio > 1m ? 1m : ratio;
    }

    /// <summary>
    /// Computes exact decimal simple return over the lookback horizon.
    /// </summary>
    public static decimal ComputeReturn(decimal oldestClose, decimal latestClose)
    {
        if (oldestClose <= 0m)
        {
            return 0m;
        }

        return (latestClose - oldestClose) / oldestClose;
    }

    /// <summary>
    /// Updates high-water mark and evaluates piecewise-linear drawdown exposure throttling
    /// down to a non-zero defensive floor (preventing permanent zero-exposure deadlock) with
    /// hysteresis recovery back to full risk budget.
    /// </summary>
    public static DrawdownBrakeResult EvaluateDrawdownBrake(
        decimal equity,
        decimal previousHighWaterMark,
        bool previouslyDefensive,
        decimal softDrawdownLimit,
        decimal hardDrawdownLimit,
        decimal recoveryDrawdownLimit,
        decimal defensiveFloorScale = 0.25m)
    {
        decimal hwm = Math.Max(previousHighWaterMark, equity);
        decimal drawdown = hwm > 0m ? Math.Max(0m, (hwm - equity) / hwm) : 0m;
        decimal floor = Math.Clamp(defensiveFloorScale, 0m, 1m);

        bool defensive = previouslyDefensive;
        if (drawdown >= hardDrawdownLimit)
        {
            defensive = true;
        }
        else if (defensive && drawdown <= recoveryDrawdownLimit)
        {
            defensive = false;
        }

        if (defensive)
        {
            return new DrawdownBrakeResult(hwm, drawdown, true, floor);
        }

        if (drawdown <= softDrawdownLimit)
        {
            return new DrawdownBrakeResult(hwm, drawdown, false, 1m);
        }

        decimal span = hardDrawdownLimit - softDrawdownLimit;
        if (span <= 0m)
        {
            return new DrawdownBrakeResult(hwm, drawdown, false, floor);
        }

        decimal progress = Math.Clamp((drawdown - softDrawdownLimit) / span, 0m, 1m);
        decimal scale = 1m - (progress * (1m - floor));
        return new DrawdownBrakeResult(hwm, drawdown, false, Math.Clamp(scale, floor, 1m));
    }

    /// <summary>
    /// Selects up to <paramref name="maxPositions"/> trend-qualified assets using asymmetric
    /// entry/hold hysteresis (incumbent trend holders stay eligible while FastEma > SlowEma;
    /// fresh entries require positive momentum and efficiency >= minEntryEfficiency), then
    /// allocates weights via inverse-volatility parity scaled to target bar volatility.
    /// </summary>
    public static Dictionary<MarketKey, decimal> ComputeTargetWeights(
        IReadOnlyList<AssetSignalSnapshot> snapshots,
        int maxPositions,
        decimal minEntryEfficiency,
        decimal targetBarVolatility,
        decimal maxSingleAssetWeight,
        decimal maxGrossExposure,
        decimal drawdownScale,
        decimal incumbentScoreBonus = 1.25m)
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        Dictionary<MarketKey, decimal> weights = new(snapshots.Count);
        foreach (AssetSignalSnapshot snapshot in snapshots)
        {
            weights[snapshot.MarketKey] = 0m;
        }

        decimal effectiveGrossCap = Math.Clamp(maxGrossExposure * drawdownScale, 0m, 1m);
        if (maxPositions <= 0 || effectiveGrossCap <= 0m || maxSingleAssetWeight <= 0m)
        {
            return weights;
        }

        List<(MarketKey Key, decimal AtrPct, decimal Score)> candidates = new();
        foreach (AssetSignalSnapshot s in snapshots)
        {
            if (!s.IsReady || s.Close <= 0m || s.Atr <= 0m)
            {
                continue;
            }

            // Primary macro trend gate applies symmetrically to entries and holds.
            if (s.FastEma <= s.SlowEma)
            {
                continue;
            }

            // Fresh entries face stricter quality, momentum, and post-stop cooldown gates;
            // already-held trend positions are retained until the trend breaks or trailing stop fires.
            if (!s.IsCurrentlyHeld)
            {
                if (s.InCooldown || s.MomentumReturn <= 0m || s.EfficiencyRatio < minEntryEfficiency)
                {
                    continue;
                }
            }

            decimal atrPct = s.Atr / s.Close;
            if (atrPct <= 0m)
            {
                continue;
            }

            decimal rawMomentum = Math.Max(s.MomentumReturn, 0.0001m);
            decimal rawEfficiency = Math.Max(s.EfficiencyRatio, 0.05m);
            decimal baseScore = (rawMomentum / atrPct) * rawEfficiency;
            decimal rankScore = s.IsCurrentlyHeld ? baseScore * Math.Max(1m, incumbentScoreBonus) : baseScore;
            candidates.Add((s.MarketKey, atrPct, rankScore));
        }

        if (candidates.Count == 0)
        {
            return weights;
        }

        List<(MarketKey Key, decimal AtrPct, decimal Score)> selected = candidates
            .OrderByDescending(c => c.Score)
            .ThenBy(c => c.Key.Value, StringComparer.Ordinal)
            .Take(maxPositions)
            .ToList();

        decimal invVolSum = 0m;
        foreach (var item in selected)
        {
            invVolSum += 1m / item.AtrPct;
        }

        if (invVolSum <= 0m)
        {
            return weights;
        }

        decimal weightedBarVol = 0m;
        List<(MarketKey Key, decimal UnitWeight)> unitWeights = new(selected.Count);
        foreach (var item in selected)
        {
            decimal u = (1m / item.AtrPct) / invVolSum;
            unitWeights.Add((item.Key, u));
            weightedBarVol += u * item.AtrPct;
        }

        decimal grossTarget = weightedBarVol > 0m && targetBarVolatility > 0m
            ? Math.Min(effectiveGrossCap, (targetBarVolatility / weightedBarVol) * drawdownScale)
            : effectiveGrossCap;

        grossTarget = Math.Clamp(grossTarget, 0m, effectiveGrossCap);

        decimal assignedSum = 0m;
        foreach (var (key, u) in unitWeights)
        {
            decimal w = Math.Min(u * grossTarget, maxSingleAssetWeight);
            weights[key] = w;
            assignedSum += w;
        }

        if (assignedSum > effectiveGrossCap && assignedSum > 0m)
        {
            decimal scaleDown = effectiveGrossCap / assignedSum;
            foreach (var (key, _) in unitWeights)
            {
                weights[key] *= scaleDown;
            }
        }

        return weights;
    }

    /// <summary>
    /// Turnover suppression deadband: always permits clean exits and fresh entries, while
    /// skipping small incremental rebalances within the deadband tolerance.
    /// </summary>
    public static bool ShouldRebalance(decimal currentWeight, decimal targetWeight, decimal deadband)
    {
        if (targetWeight <= 0m && currentWeight > 0m)
        {
            return true;
        }

        if (currentWeight <= 0m && targetWeight > 0m)
        {
            return true;
        }

        return Math.Abs(targetWeight - currentWeight) >= deadband;
    }

    /// <summary>
    /// Monotonically ratchets a long Chandelier ATR stop strictly upward; never loosens an existing stop.
    /// </summary>
    public static decimal ComputeRatchetedLongStop(decimal? existingStop, decimal close, decimal atr, decimal stopAtrMultiple)
    {
        decimal candidate = close - (stopAtrMultiple * atr);
        if (candidate <= 0m)
        {
            return existingStop ?? 0m;
        }

        return existingStop is { } prev ? Math.Max(prev, candidate) : candidate;
    }
}
