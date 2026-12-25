using Bytex.Core.Model;
using Bytex.Core.Model.Identifiers;
using Bytex.Core.Model.Instruments;
using Bytex.Core.Model.Primitives;

namespace Newgodev.Strategies.FundingDispersionCarry;

public readonly record struct WickClimaxSignal(bool VetoNewLong, bool VetoNewShort);

public readonly record struct DrawdownBrakeResult(decimal HighWaterMark, decimal ExposureScale, bool DefensiveMode);

public readonly record struct FundingAssetSnapshot(
    MarketKey MarketKey,
    bool IsReady,
    bool FundingReady,
    int CurrentDirection,
    decimal LastClose,
    decimal ExpectedFunding8h,
    decimal RealizedVol,
    bool LongVetoed,
    bool ShortVetoed);

public readonly record struct WeightAllocationResult(
    Dictionary<MarketKey, decimal> Weights,
    decimal RealizedSpread8h,
    bool PassedDispersionHurdle,
    int LongCount,
    int ShortCount);

/// <summary>
/// Pure-decimal quantitative primitives for 20-perpetual cross-sectional funding-dispersion carry,
/// liquidation-climax wick vetoes, inverse-volatility exact dollar-neutral allocation,
/// deterministic integer permutation shuffling, and non-crossing passive limit pricing.
/// </summary>
public static class FundingDispersionMath
{
    private const decimal SqrtScaleThreshold = 1_000_000_000_000m;
    private const decimal SqrtScaleFactor = 1_000_000m;

    /// <summary>
    /// Computes the square root of a non-negative decimal using pure-decimal Newton-Raphson iteration.
    /// Zero binary floating-point instructions are used anywhere.
    /// </summary>
    public static decimal ComputeDecimalSqrt(decimal value)
    {
        if (value <= 0m)
        {
            return 0m;
        }

        if (value == 1m)
        {
            return 1m;
        }

        decimal scale = 1m;
        decimal scaled = value;
        while (scaled >= SqrtScaleThreshold)
        {
            scaled /= SqrtScaleThreshold;
            scale *= SqrtScaleFactor;
        }

        decimal x = scaled >= 1m ? scaled / 2m : 1m;
        if (x <= 0m)
        {
            x = 1m;
        }

        for (int i = 0; i < 64; i++)
        {
            decimal next = (x + (scaled / x)) / 2m;
            decimal diff = next >= x ? next - x : x - next;
            if (diff <= (next * 0.000000000000000000000001m))
            {
                x = next;
                break;
            }

            x = next;
        }

        return x * scale;
    }

    public static decimal UpdateEma(decimal? previous, decimal sample, int period)
    {
        if (period < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(period), "EMA period must be >= 1.");
        }

        if (!previous.HasValue || period == 1)
        {
            return sample;
        }

        decimal alpha = 2m / (period + 1m);
        return previous.Value + (alpha * (sample - previous.Value));
    }

    public static decimal UpdateAtr(decimal? previousAtr, decimal high, decimal low, decimal? previousClose, int period)
    {
        if (period < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(period), "ATR period must be >= 1.");
        }

        decimal hl = high >= low ? high - low : 0m;
        decimal tr = hl;
        if (previousClose.HasValue && previousClose.Value > 0m)
        {
            decimal hc = Math.Abs(high - previousClose.Value);
            decimal lc = Math.Abs(low - previousClose.Value);
            if (hc > tr)
            {
                tr = hc;
            }

            if (lc > tr)
            {
                tr = lc;
            }
        }

        if (!previousAtr.HasValue || period == 1)
        {
            return tr;
        }

        return ((previousAtr.Value * (period - 1m)) + tr) / period;
    }

    /// <summary>
    /// Computes sample realized volatility over simple bar-to-bar close returns purely in decimal.
    /// Returns 0m when fewer than volWindowBars + 1 closes are available or prices are flat.
    /// </summary>
    public static decimal ComputeRealizedVolatility(IReadOnlyList<decimal> closes, int volWindowBars)
    {
        if (volWindowBars < 2 || closes.Count < volWindowBars + 1)
        {
            return 0m;
        }

        int startIdx = closes.Count - volWindowBars;
        decimal[] returns = new decimal[volWindowBars];
        decimal sum = 0m;

        for (int i = 0; i < volWindowBars; i++)
        {
            decimal prev = closes[startIdx + i - 1];
            decimal curr = closes[startIdx + i];
            if (prev <= 0m || curr <= 0m)
            {
                return 0m;
            }

            decimal r = (curr - prev) / prev;
            returns[i] = r;
            sum += r;
        }

        decimal mean = sum / volWindowBars;
        decimal sumSq = 0m;
        for (int i = 0; i < volWindowBars; i++)
        {
            decimal dev = returns[i] - mean;
            sumSq += dev * dev;
        }

        decimal variance = sumSq / (volWindowBars - 1);
        return variance > 0m ? ComputeDecimalSqrt(variance) : 0m;
    }

    public static decimal ComputeBlendedFunding(decimal fastEma, decimal slowEma, decimal fastWeight)
    {
        decimal clamped = fastWeight < 0m ? 0m : fastWeight > 1m ? 1m : fastWeight;
        return (clamped * fastEma) + ((1m - clamped) * slowEma);
    }

    /// <summary>
    /// Detects 4h liquidation-climax candles where violent squeeze or waterfall dynamics
    /// make entering new carry legs against the climax dangerous.
    /// </summary>
    public static WickClimaxSignal ClassifyWickClimax(
        decimal open,
        decimal high,
        decimal low,
        decimal close,
        decimal atr,
        decimal rangeAtrMult,
        decimal wickDominanceRatio,
        decimal climaxBodyRatio)
    {
        if (atr <= 0m || high <= low)
        {
            return new WickClimaxSignal(false, false);
        }

        decimal range = high - low;
        if (range < (atr * rangeAtrMult))
        {
            return new WickClimaxSignal(false, false);
        }

        decimal upperBody = open >= close ? open : close;
        decimal lowerBody = open <= close ? open : close;
        decimal upperWick = high - upperBody;
        decimal lowerWick = lowerBody - low;
        decimal body = close - open;
        decimal absBody = Math.Abs(body);

        decimal upperWickShare = upperWick / range;
        decimal lowerWickShare = lowerWick / range;
        decimal bodyShare = absBody / range;

        bool blowOffTopWick = upperWickShare >= wickDominanceRatio;
        bool waterfallCrashBody = body < 0m && bodyShare >= climaxBodyRatio;
        bool vetoNewLong = blowOffTopWick || waterfallCrashBody;

        bool capitulationFlushWick = lowerWickShare >= wickDominanceRatio;
        bool shortSqueezeImpulseBody = body > 0m && bodyShare >= climaxBodyRatio;
        bool vetoNewShort = capitulationFlushWick || shortSqueezeImpulseBody;

        return new WickClimaxSignal(vetoNewLong, vetoNewShort);
    }

    /// <summary>
    /// Deterministic pure-integer SplitMix64 Fisher-Yates shuffle used strictly for
    /// cross-sectional permutation testing. Produces identical sequences across all runtimes.
    /// </summary>
    public static decimal[] DeterministicPermute(IReadOnlyList<decimal> values, int seed, int stepIndex)
    {
        decimal[] result = new decimal[values.Count];
        for (int i = 0; i < values.Count; i++)
        {
            result[i] = values[i];
        }

        if (result.Length <= 1)
        {
            return result;
        }

        ulong state = unchecked(((ulong)(uint)seed * 0x9E3779B97F4A7C15UL) ^ ((ulong)(uint)stepIndex * 0xBF58476D1CE4E5B9UL) ^ 0x94D049BB133111EBUL);
        for (int i = result.Length - 1; i > 0; i--)
        {
            ulong rand = NextSplitMix64(ref state);
            int j = (int)(rand % (ulong)(i + 1));
            (result[i], result[j]) = (result[j], result[i]);
        }

        return result;
    }

    private static ulong NextSplitMix64(ref ulong state)
    {
        unchecked
        {
            state += 0x9E3779B97F4A7C15UL;
            ulong z = state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>
    /// Selects cross-sectional Long (lowest/negative funding) and Short (highest positive funding)
    /// baskets with directional wick-climax vetoes, incumbent hysteresis, dispersion fee-hurdle cash hold,
    /// and inverse-volatility capped weighting preserving exact zero net dollar exposure.
    /// </summary>
    public static WeightAllocationResult ComputeDollarNeutralFundingWeights(
        IReadOnlyList<FundingAssetSnapshot> snapshots,
        bool useFundingSignal,
        int legsPerSide,
        int minActiveLegsPerSide,
        decimal minFundingSpread8h,
        decimal carryHysteresis8h,
        decimal targetGrossExposure,
        decimal maxSingleAssetWeight,
        decimal minRealizedVolFloor,
        decimal exposureScale,
        int? permutationSeed = null,
        int rebalanceStepIndex = 0)
    {
        Dictionary<MarketKey, decimal> weights = new(snapshots.Count);
        foreach (FundingAssetSnapshot snap in snapshots)
        {
            weights[snap.MarketKey] = 0m;
        }

        if (!useFundingSignal || legsPerSide < 1 || exposureScale <= 0m || targetGrossExposure <= 0m)
        {
            return new WeightAllocationResult(weights, 0m, false, 0, 0);
        }

        List<FundingAssetSnapshot> eligible = snapshots
            .Where(s => s.IsReady && s.FundingReady && s.LastClose > 0m && s.RealizedVol > 0m)
            .OrderBy(s => s.MarketKey.Value, StringComparer.Ordinal)
            .ToList();

        int requiredPerSide = Math.Max(1, Math.Min(minActiveLegsPerSide, legsPerSide));
        if (eligible.Count < (requiredPerSide * 2))
        {
            return new WeightAllocationResult(weights, 0m, false, 0, 0);
        }

        // Apply optional deterministic cross-sectional permutation of expected funding scores.
        if (permutationSeed.HasValue)
        {
            decimal[] rawScores = new decimal[eligible.Count];
            for (int i = 0; i < eligible.Count; i++)
            {
                rawScores[i] = eligible[i].ExpectedFunding8h;
            }

            decimal[] permuted = DeterministicPermute(rawScores, permutationSeed.Value, rebalanceStepIndex);
            for (int i = 0; i < eligible.Count; i++)
            {
                eligible[i] = eligible[i] with { ExpectedFunding8h = permuted[i] };
            }
        }

        int targetLegs = Math.Min(legsPerSide, eligible.Count / 2);

        // Long basket: lowest / most negative funding first. Incumbent longs get a hysteresis stickiness advantage.
        // Veto blocks NEW long entries (CurrentDirection <= 0); incumbent longs are not force-churned by a brief wick.
        List<FundingAssetSnapshot> longCandidates = eligible
            .Where(s => !(s.LongVetoed && s.CurrentDirection <= 0))
            .OrderBy(s => s.ExpectedFunding8h - (s.CurrentDirection > 0 ? carryHysteresis8h : 0m))
            .ThenBy(s => s.MarketKey.Value, StringComparer.Ordinal)
            .ToList();

        // Short basket: highest positive funding first. Incumbent shorts get a hysteresis stickiness advantage.
        List<FundingAssetSnapshot> shortCandidates = eligible
            .Where(s => !(s.ShortVetoed && s.CurrentDirection >= 0))
            .OrderByDescending(s => s.ExpectedFunding8h + (s.CurrentDirection < 0 ? carryHysteresis8h : 0m))
            .ThenBy(s => s.MarketKey.Value, StringComparer.Ordinal)
            .ToList();

        // Greedily assign non-overlapping Top-K Short and Bottom-K Long pairs alternating strongest carry extremes.
        List<FundingAssetSnapshot> longBasket = new(targetLegs);
        List<FundingAssetSnapshot> shortBasket = new(targetLegs);
        HashSet<MarketKey> assigned = new();

        int li = 0;
        int si = 0;
        while ((longBasket.Count < targetLegs || shortBasket.Count < targetLegs)
               && (li < longCandidates.Count || si < shortCandidates.Count))
        {
            if (shortBasket.Count < targetLegs)
            {
                while (si < shortCandidates.Count && assigned.Contains(shortCandidates[si].MarketKey))
                {
                    si++;
                }

                if (si < shortCandidates.Count)
                {
                    FundingAssetSnapshot pick = shortCandidates[si++];
                    shortBasket.Add(pick);
                    assigned.Add(pick.MarketKey);
                }
            }

            if (longBasket.Count < targetLegs)
            {
                while (li < longCandidates.Count && assigned.Contains(longCandidates[li].MarketKey))
                {
                    li++;
                }

                if (li < longCandidates.Count)
                {
                    FundingAssetSnapshot pick = longCandidates[li++];
                    longBasket.Add(pick);
                    assigned.Add(pick.MarketKey);
                }
            }
        }

        if (longBasket.Count < requiredPerSide || shortBasket.Count < requiredPerSide)
        {
            return new WeightAllocationResult(weights, 0m, false, 0, 0);
        }

        decimal avgLongFunding = longBasket.Sum(s => s.ExpectedFunding8h) / longBasket.Count;
        decimal avgShortFunding = shortBasket.Sum(s => s.ExpectedFunding8h) / shortBasket.Count;
        decimal realizedSpread8h = avgShortFunding - avgLongFunding;

        if (realizedSpread8h < minFundingSpread8h)
        {
            return new WeightAllocationResult(weights, realizedSpread8h, false, 0, 0);
        }

        decimal rawSideBudget = (targetGrossExposure * exposureScale) / 2m;
        decimal maxFeasibleLong = longBasket.Count * maxSingleAssetWeight;
        decimal maxFeasibleShort = shortBasket.Count * maxSingleAssetWeight;
        decimal sideBudget = Math.Min(rawSideBudget, Math.Min(maxFeasibleLong, maxFeasibleShort));
        if (sideBudget <= 0m)
        {
            return new WeightAllocationResult(weights, realizedSpread8h, false, 0, 0);
        }

        Dictionary<MarketKey, decimal> longSide = AllocateInverseVolSide(longBasket, sideBudget, maxSingleAssetWeight, minRealizedVolFloor);
        Dictionary<MarketKey, decimal> shortSide = AllocateInverseVolSide(shortBasket, sideBudget, maxSingleAssetWeight, minRealizedVolFloor);

        foreach (KeyValuePair<MarketKey, decimal> kv in longSide)
        {
            weights[kv.Key] = kv.Value;
        }

        foreach (KeyValuePair<MarketKey, decimal> kv in shortSide)
        {
            weights[kv.Key] = -kv.Value;
        }

        return new WeightAllocationResult(weights, realizedSpread8h, true, longBasket.Count, shortBasket.Count);
    }

    private static Dictionary<MarketKey, decimal> AllocateInverseVolSide(
        IReadOnlyList<FundingAssetSnapshot> basket,
        decimal sideBudget,
        decimal maxSingleWeight,
        decimal minVolFloor)
    {
        int n = basket.Count;
        decimal[] w = new decimal[n];
        bool[] capped = new bool[n];
        decimal[] invVol = new decimal[n];

        for (int i = 0; i < n; i++)
        {
            decimal effectiveVol = basket[i].RealizedVol > minVolFloor ? basket[i].RealizedVol : minVolFloor;
            invVol[i] = 1m / effectiveVol;
        }

        decimal remainingBudget = sideBudget;
        for (int iter = 0; iter < n + 2; iter++)
        {
            decimal uncappedInvSum = 0m;
            for (int i = 0; i < n; i++)
            {
                if (!capped[i])
                {
                    uncappedInvSum += invVol[i];
                }
            }

            if (uncappedInvSum <= 0m || remainingBudget <= 0m)
            {
                break;
            }

            bool newlyCapped = false;
            for (int i = 0; i < n; i++)
            {
                if (capped[i])
                {
                    continue;
                }

                decimal candidate = remainingBudget * (invVol[i] / uncappedInvSum);
                if (candidate > maxSingleWeight)
                {
                    w[i] = maxSingleWeight;
                    capped[i] = true;
                    remainingBudget -= maxSingleWeight;
                    newlyCapped = true;
                }
                else
                {
                    w[i] = candidate;
                }
            }

            if (!newlyCapped)
            {
                break;
            }
        }

        // Absorb any 1e-24 decimal rounding residue on the largest uncapped leg so side sums exactly to sideBudget.
        decimal total = 0m;
        int absorbIdx = -1;
        decimal bestRoom = -1m;
        for (int i = 0; i < n; i++)
        {
            total += w[i];
            if (!capped[i])
            {
                decimal room = maxSingleWeight - w[i];
                if (room > bestRoom)
                {
                    bestRoom = room;
                    absorbIdx = i;
                }
            }
        }

        decimal diff = sideBudget - total;
        if (absorbIdx >= 0 && diff != 0m)
        {
            decimal adjusted = w[absorbIdx] + diff;
            if (adjusted >= 0m && adjusted <= maxSingleWeight)
            {
                w[absorbIdx] = adjusted;
            }
        }

        Dictionary<MarketKey, decimal> result = new(n);
        for (int i = 0; i < n; i++)
        {
            result[basket[i].MarketKey] = w[i];
        }

        return result;
    }

    public static DrawdownBrakeResult EvaluateDrawdownBrake(
        decimal equity,
        decimal previousHighWaterMark,
        bool defensiveModeLatched,
        decimal softDrawdownLimit,
        decimal hardDrawdownLimit,
        decimal recoveryDrawdownLimit,
        decimal defensiveFloorScale)
    {
        decimal hwm = equity > previousHighWaterMark ? equity : previousHighWaterMark;
        if (hwm <= 0m)
        {
            return new DrawdownBrakeResult(hwm, 1m, false);
        }

        decimal drawdown = (hwm - equity) / hwm;
        if (drawdown < 0m)
        {
            drawdown = 0m;
        }

        bool defensive = defensiveModeLatched;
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
            return new DrawdownBrakeResult(hwm, defensiveFloorScale, true);
        }

        if (drawdown <= softDrawdownLimit)
        {
            return new DrawdownBrakeResult(hwm, 1m, false);
        }

        decimal span = hardDrawdownLimit - softDrawdownLimit;
        decimal progress = span > 0m ? (drawdown - softDrawdownLimit) / span : 1m;
        decimal scale = 1m - (progress * (1m - defensiveFloorScale));
        if (scale < defensiveFloorScale)
        {
            scale = defensiveFloorScale;
        }

        return new DrawdownBrakeResult(hwm, scale, false);
    }

    public static bool ShouldRebalance(decimal currentWeight, decimal targetWeight, decimal deadband)
    {
        if (currentWeight == 0m && targetWeight == 0m)
        {
            return false;
        }

        if (currentWeight == 0m || targetWeight == 0m)
        {
            return true;
        }

        if ((currentWeight > 0m && targetWeight < 0m) || (currentWeight < 0m && targetWeight > 0m))
        {
            return true;
        }

        return Math.Abs(targetWeight - currentWeight) >= deadband;
    }

    public static bool IsScheduledRebalanceStep(int barStepsElapsed, int warmupBars, int intervalBars, int phaseOffsetBars)
    {
        if (barStepsElapsed < warmupBars || intervalBars < 1)
        {
            return false;
        }

        if (intervalBars == 1)
        {
            return true;
        }

        int normalizedOffset = ((phaseOffsetBars % intervalBars) + intervalBars) % intervalBars;
        int mod = ((barStepsElapsed - normalizedOffset) % intervalBars + intervalBars) % intervalBars;
        return mod == 0;
    }

    /// <summary>
    /// Computes a strictly non-crossing passive PostOnly limit price sitting at least 1 price tick
    /// behind the reference close (below close for Buy, above close for Sell).
    /// </summary>
    public static Price ComputePassiveLimitPrice(
        Instrument instrument,
        OrderSide side,
        decimal referenceClose,
        decimal passiveOffsetBps)
    {
        decimal tick = instrument.PriceIncrement.Value;
        decimal closeAligned = instrument.MakePrice(referenceClose).Value;
        if (tick <= 0m)
        {
            return instrument.MakePrice(referenceClose);
        }

        decimal rawOffset = referenceClose * (Math.Max(0m, passiveOffsetBps) / 10_000m);
        decimal ticksOffset = Math.Ceiling(rawOffset / tick);
        if (ticksOffset < 1m)
        {
            ticksOffset = 1m;
        }

        decimal targetPx;
        if (side == OrderSide.Buy)
        {
            targetPx = closeAligned - (ticksOffset * tick);
            if (targetPx >= closeAligned)
            {
                targetPx = closeAligned - tick;
            }

            if (targetPx < tick)
            {
                targetPx = tick;
            }
        }
        else
        {
            targetPx = closeAligned + (ticksOffset * tick);
            if (targetPx <= closeAligned)
            {
                targetPx = closeAligned + tick;
            }
        }

        return instrument.MakePrice(targetPx);
    }
}
