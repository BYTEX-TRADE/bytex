using Bytex.Core.Model.Identifiers;

namespace Newgodev.Strategies.FundingCarryRegime;

internal sealed record FundingAssetSnapshot(
    MarketKey MarketKey,
    bool IsReady,
    int CurrentDirection,
    bool InCooldown,
    decimal Close,
    decimal FastEma,
    decimal SlowEma,
    decimal Atr,
    decimal FundingEma,
    decimal FundingZScore,
    int FundingSamples);

internal readonly record struct DrawdownBrakeResult(
    decimal HighWaterMark,
    decimal Drawdown,
    decimal ExposureScale,
    bool DefensiveMode);

internal readonly record struct MacroBreadthResult(
    decimal BullBreadth,
    decimal BearBreadth,
    int ReadyCount);

/// <summary>
/// Pure decimal quantitative math for FundingCarryRegime.
/// Implements a two-sleeve perpetual futures architecture:
///   1) Core Cross-Sectional Funding-Carry Sleeve (Asness-Moskowitz-Pedersen linear rank weights):
///      longs the lowest smoothed-funding perpetuals and shorts the highest smoothed-funding perpetuals
///      with zero net market beta, harvesting both structural 8h funding differentials and crowding unwinds.
///   2) Macro Regime Breadth Overlay: adds modest directional exposure only when universe breadth reaches
///      unanimous/high bull or bear consensus (with strict funding crowding/squeeze gates), staying
///      dollar-neutral during choppy transition regimes.
/// Zero floating-point operations are used anywhere for bit-for-bit determinism across platforms.
/// </summary>
internal static class FundingCarryMath
{
    public static decimal UpdateEma(decimal? previous, decimal sample, int period)
    {
        if (period <= 1 || previous is not { } prev)
        {
            return sample;
        }

        decimal alpha = 2m / (period + 1m);
        return (alpha * sample) + ((1m - alpha) * prev);
    }

    public static decimal ComputeDecimalSqrt(decimal value)
    {
        if (value <= 0m)
        {
            return 0m;
        }

        decimal guess = value >= 1m ? value / 2m : 1m;
        for (int i = 0; i < 28; i++)
        {
            decimal next = (guess + (value / guess)) / 2m;
            if (Math.Abs(next - guess) <= 1e-18m)
            {
                return next;
            }

            guess = next;
        }

        return guess;
    }

    public static decimal ComputeFundingZScore(IReadOnlyList<decimal> rates, decimal probeRate)
    {
        if (rates.Count < 6)
        {
            return 0m;
        }

        decimal sum = 0m;
        for (int i = 0; i < rates.Count; i++)
        {
            sum += rates[i];
        }

        decimal mean = sum / rates.Count;
        decimal sumSq = 0m;
        for (int i = 0; i < rates.Count; i++)
        {
            decimal diff = rates[i] - mean;
            sumSq += diff * diff;
        }

        decimal variance = sumSq / rates.Count;
        decimal std = ComputeDecimalSqrt(variance);
        if (std <= 1e-8m)
        {
            return 0m;
        }

        return (probeRate - mean) / std;
    }

    public static MacroBreadthResult ComputeMacroBreadth(IReadOnlyList<FundingAssetSnapshot> snapshots)
    {
        int ready = 0;
        int bull = 0;
        int bear = 0;

        for (int i = 0; i < snapshots.Count; i++)
        {
            FundingAssetSnapshot s = snapshots[i];
            if (!s.IsReady || s.SlowEma <= 0m || s.Close <= 0m)
            {
                continue;
            }

            ready++;
            if (s.Close > s.SlowEma && s.FastEma > s.SlowEma)
            {
                bull++;
            }
            else if (s.Close < s.SlowEma && s.FastEma < s.SlowEma)
            {
                bear++;
            }
        }

        if (ready == 0)
        {
            return new MacroBreadthResult(0m, 0m, 0);
        }

        return new MacroBreadthResult((decimal)bull / ready, (decimal)bear / ready, ready);
    }

    /// <summary>
    /// Computes deterministic signed target portfolio weights across the perpetual universe.
    /// Assets are ranked ascending by smoothed FundingEma (lowest funding = best carry long;
    /// highest funding = best carry short), with incumbent hysteresis bias to suppress rank-boundary churn.
    /// </summary>
    public static Dictionary<MarketKey, decimal> ComputeTargetSignedWeights(
        IReadOnlyList<FundingAssetSnapshot> snapshots,
        int minFundingSamples,
        decimal minFundingSpreadRate,
        decimal rankHysteresisRate,
        decimal coreGrossExposure,
        decimal overlayGrossExposure,
        int overlayTopLegs,
        decimal bullBreadthThreshold,
        decimal bearBreadthThreshold,
        decimal maxLongFundingRate,
        decimal maxShortNegativeFundingRate,
        decimal maxSingleAssetWeight,
        decimal maxGrossExposure,
        decimal exposureScale)
    {
        Dictionary<MarketKey, decimal> weights = new(snapshots.Count);
        foreach (FundingAssetSnapshot s in snapshots)
        {
            weights[s.MarketKey] = 0m;
        }

        if (exposureScale <= 0m || maxGrossExposure <= 0m || maxSingleAssetWeight <= 0m)
        {
            return weights;
        }

        List<FundingAssetSnapshot> eligible = new(snapshots.Count);
        for (int i = 0; i < snapshots.Count; i++)
        {
            FundingAssetSnapshot s = snapshots[i];
            if (s.IsReady && !s.InCooldown && s.Close > 0m && s.FundingSamples >= minFundingSamples)
            {
                eligible.Add(s);
            }
        }

        if (eligible.Count < 2)
        {
            return weights;
        }

        // Compute raw funding dispersion before applying incumbent hysteresis.
        decimal minFunding = eligible[0].FundingEma;
        decimal maxFunding = eligible[0].FundingEma;
        for (int i = 1; i < eligible.Count; i++)
        {
            if (eligible[i].FundingEma < minFunding)
            {
                minFunding = eligible[i].FundingEma;
            }

            if (eligible[i].FundingEma > maxFunding)
            {
                maxFunding = eligible[i].FundingEma;
            }
        }

        decimal fundingSpread = maxFunding - minFunding;

        // Sort ascending by effective funding rate (lowest funding first = Long; highest funding last = Short).
        // Incumbent hysteresis gently favors keeping existing longs lower and existing shorts higher
        // to avoid whipsawing adjacent assets when their funding rates nearly tie.
        eligible.Sort((a, b) =>
        {
            decimal effA = a.FundingEma - (a.CurrentDirection * rankHysteresisRate);
            decimal effB = b.FundingEma - (b.CurrentDirection * rankHysteresisRate);
            int cmp = effA.CompareTo(effB);
            return cmp != 0
                ? cmp
                : string.CompareOrdinal(a.MarketKey.Value, b.MarketKey.Value);
        });

        // Sleeve 1: Dollar-Neutral Cross-Sectional Funding-Carry Core (Asness linear rank weights).
        if (coreGrossExposure > 0m && fundingSpread >= minFundingSpreadRate)
        {
            int n = eligible.Count;
            decimal mid = (n - 1m) / 2m;
            decimal sumAbsRaw = 0m;
            for (int i = 0; i < n; i++)
            {
                sumAbsRaw += Math.Abs(mid - i);
            }

            if (sumAbsRaw > 0m)
            {
                decimal effectiveCoreGross = coreGrossExposure * exposureScale;
                for (int i = 0; i < n; i++)
                {
                    decimal raw = mid - i; // positive for lowest funding (Long), negative for highest funding (Short)
                    weights[eligible[i].MarketKey] += (raw / sumAbsRaw) * effectiveCoreGross;
                }
            }
        }

        // Sleeve 2: Macro Regime Breadth Overlay (only engages when broad universe consensus aligns).
        MacroBreadthResult breadth = ComputeMacroBreadth(snapshots);
        if (overlayGrossExposure > 0m && overlayTopLegs > 0 && breadth.ReadyCount >= 2)
        {
            int legs = Math.Min(overlayTopLegs, eligible.Count);
            decimal effectiveOverlay = overlayGrossExposure * exposureScale;

            if (breadth.BullBreadth >= bullBreadthThreshold)
            {
                // Add long tilt to lowest-funding leaders whose funding is not overheated.
                List<MarketKey> longTargets = new(legs);
                for (int i = 0; i < eligible.Count && longTargets.Count < legs; i++)
                {
                    if (eligible[i].FundingEma <= maxLongFundingRate)
                    {
                        longTargets.Add(eligible[i].MarketKey);
                    }
                }

                if (longTargets.Count > 0)
                {
                    decimal perLeg = effectiveOverlay / longTargets.Count;
                    for (int i = 0; i < longTargets.Count; i++)
                    {
                        weights[longTargets[i]] += perLeg;
                    }
                }
            }
            else if (breadth.BearBreadth >= bearBreadthThreshold)
            {
                // Add short tilt to highest-funding laggards whose funding is non-squeeze (positive / near-zero).
                List<MarketKey> shortTargets = new(legs);
                for (int i = eligible.Count - 1; i >= 0 && shortTargets.Count < legs; i--)
                {
                    if (eligible[i].FundingEma >= -maxShortNegativeFundingRate)
                    {
                        shortTargets.Add(eligible[i].MarketKey);
                    }
                }

                if (shortTargets.Count > 0)
                {
                    decimal perLeg = effectiveOverlay / shortTargets.Count;
                    for (int i = 0; i < shortTargets.Count; i++)
                    {
                        weights[shortTargets[i]] -= perLeg;
                    }
                }
            }
        }

        // Enforce per-asset cap and portfolio gross cap proportionally.
        decimal assetCap = maxSingleAssetWeight * exposureScale;
        decimal grossAbs = 0m;
        for (int i = 0; i < snapshots.Count; i++)
        {
            MarketKey key = snapshots[i].MarketKey;
            decimal clamped = Math.Clamp(weights[key], -assetCap, assetCap);
            weights[key] = clamped;
            grossAbs += Math.Abs(clamped);
        }

        decimal effectiveGrossCap = maxGrossExposure * exposureScale;
        if (grossAbs > effectiveGrossCap && grossAbs > 0m)
        {
            decimal scale = effectiveGrossCap / grossAbs;
            for (int i = 0; i < snapshots.Count; i++)
            {
                MarketKey key = snapshots[i].MarketKey;
                weights[key] *= scale;
            }
        }

        return weights;
    }

    public static DrawdownBrakeResult EvaluateDrawdownBrake(
        decimal equity,
        decimal priorHighWaterMark,
        bool priorDefensiveMode,
        decimal softDrawdownLimit,
        decimal hardDrawdownLimit,
        decimal recoveryDrawdownLimit,
        decimal defensiveFloorScale)
    {
        decimal hwm = Math.Max(priorHighWaterMark, equity);
        decimal dd = hwm > 0m ? Math.Max(0m, (hwm - equity) / hwm) : 0m;

        bool defensive = priorDefensiveMode;
        if (dd >= hardDrawdownLimit)
        {
            defensive = true;
        }
        else if (priorDefensiveMode && dd <= recoveryDrawdownLimit)
        {
            defensive = false;
        }

        decimal scale;
        if (defensive)
        {
            scale = defensiveFloorScale;
        }
        else if (dd <= softDrawdownLimit)
        {
            scale = 1m;
        }
        else
        {
            decimal span = hardDrawdownLimit - softDrawdownLimit;
            decimal progress = span > 0m ? Math.Clamp((dd - softDrawdownLimit) / span, 0m, 1m) : 1m;
            scale = 1m - (progress * (1m - defensiveFloorScale));
        }

        return new DrawdownBrakeResult(hwm, dd, Math.Clamp(scale, 0m, 1m), defensive);
    }

    public static bool ShouldRebalance(decimal currentSignedWeight, decimal targetSignedWeight, decimal deadband)
    {
        if (currentSignedWeight == 0m && targetSignedWeight != 0m)
        {
            return true;
        }

        if (currentSignedWeight != 0m && targetSignedWeight == 0m)
        {
            return true;
        }

        if ((currentSignedWeight > 0m && targetSignedWeight < 0m)
            || (currentSignedWeight < 0m && targetSignedWeight > 0m))
        {
            return true;
        }

        if (currentSignedWeight == 0m && targetSignedWeight == 0m)
        {
            return false;
        }

        return Math.Abs(targetSignedWeight - currentSignedWeight) >= deadband;
    }

    public static decimal ComputeRatchetedStop(
        bool isLong,
        decimal? priorStopPrice,
        decimal closePrice,
        decimal atr,
        decimal stopAtrMultiple)
    {
        if (closePrice <= 0m || atr <= 0m || stopAtrMultiple <= 0m)
        {
            return priorStopPrice ?? 0m;
        }

        if (isLong)
        {
            decimal candidate = closePrice - (atr * stopAtrMultiple);
            if (candidate <= 0m)
            {
                return priorStopPrice ?? 0m;
            }

            return priorStopPrice is { } prev && prev > 0m
                ? Math.Max(prev, candidate)
                : candidate;
        }
        else
        {
            decimal candidate = closePrice + (atr * stopAtrMultiple);
            return priorStopPrice is { } prev && prev > 0m
                ? Math.Min(prev, candidate)
                : candidate;
        }
    }
}
