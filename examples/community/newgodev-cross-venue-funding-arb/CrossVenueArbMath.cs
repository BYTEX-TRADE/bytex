namespace Newgodev.Strategies.CrossVenueFundingArb;

internal readonly record struct BasisStats(
    bool IsValid,
    decimal CurrentBasis,
    decimal RollingMean,
    decimal RollingStd,
    decimal ZScore);

internal enum ArbAction
{
    HoldFlat = 0,
    HoldOpen = 1,
    EnterShortALongB = 2,
    EnterLongAShortB = 3,
    ExitSpreadDecay = 4,
    ExitEmergencyInversion = 5,
    ExitBasisBlowout = 6,
}

internal readonly record struct ArbDecision(
    ArbAction Action,
    bool ShouldBeOpen,
    int TargetDirection,
    decimal ConservativeSpread8h,
    decimal AnnualizedSpreadApr,
    decimal ExpectedNetEdge,
    decimal AlignedBasis);

internal readonly record struct ArbCandidate(
    string PairName,
    bool IsCurrentlyOpen,
    bool Eligible,
    decimal ExpectedNetEdge);

internal readonly record struct DrawdownBrakeResult(
    decimal HighWaterMark,
    decimal Drawdown,
    decimal ExposureScale,
    bool DefensiveMode);

internal readonly record struct VenuePairExposure(
    string PairName,
    decimal VenueAUnrealizedPnl,
    decimal VenueBUnrealizedPnl,
    decimal SingleLegNotional);

/// <summary>
/// 100% pure-decimal quantitative engine for CrossVenueFundingArb.
/// Zero IEEE-754 binary floating-point arithmetic is used anywhere
/// to guarantee bit-for-bit deterministic execution across platforms.
/// </summary>
internal static class CrossVenueArbMath
{
    private const decimal SettlementsPerDay = 3m;
    private const decimal SettlementsPerYear = 1095m;
    private const decimal StdFloor = 1e-8m;
    private const long EightHoursMs = 8L * 3600L * 1000L;
    private const long HalfHourMs = 1800L * 1000L;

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
        for (int i = 0; i < 40; i++)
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

    /// <summary>
    /// Snaps a millisecond UTC funding timestamp into its canonical 8-hour settlement bucket
    /// (00:00 / 08:00 / 16:00 UTC), absorbing small venue timestamp jitter (+1..15 ms on Binance).
    /// Any intermediate 4h settlement naturally aggregates into its enclosing 8h bucket.
    /// </summary>
    public static long ToFundingBucket8h(long timestampMs)
    {
        if (timestampMs <= 0L)
        {
            return 0L;
        }

        return (timestampMs + HalfHourMs) / EightHoursMs;
    }

    /// <summary>
    /// Computes relative cross-exchange perpetual basis: (priceA - priceB) / midPrice.
    /// Positive means Venue A trades at a premium to Venue B (favorable when Short A / Long B).
    /// </summary>
    public static decimal ComputeCrossBasis(decimal priceA, decimal priceB)
    {
        if (priceA <= 0m || priceB <= 0m)
        {
            return 0m;
        }

        decimal mid = (priceA + priceB) / 2m;
        return mid > 0m ? (priceA - priceB) / mid : 0m;
    }

    public static BasisStats ComputeBasisStats(IReadOnlyList<decimal> basisHistory)
    {
        int n = basisHistory.Count;
        if (n < 6)
        {
            return default;
        }

        decimal sum = 0m;
        for (int i = 0; i < n; i++)
        {
            sum += basisHistory[i];
        }

        decimal mean = sum / n;
        decimal sumSq = 0m;
        for (int i = 0; i < n; i++)
        {
            decimal diff = basisHistory[i] - mean;
            sumSq += diff * diff;
        }

        decimal std = ComputeDecimalSqrt(sumSq / n);
        decimal current = basisHistory[n - 1];
        decimal z = std > StdFloor ? (current - mean) / std : 0m;
        return new BasisStats(true, current, mean, std, z);
    }

    /// <summary>
    /// Evaluates fee-amortized expected net edge over a target holding horizon for an aligned direction:
    /// ExpectedNetEdge = (conservativeSpread8h * 3 * expectedHoldDays) + basisTerm - roundTripFeeRate.
    /// Favorable cross-venue basis is credited conservatively at 0.5x; adverse basis is penalized at full 1.0x.
    /// </summary>
    public static decimal ComputeExpectedNetEdge(
        decimal conservativeSpread8h,
        decimal alignedBasis,
        decimal expectedHoldDays,
        decimal roundTripFeeRate)
    {
        decimal expectedCarry = conservativeSpread8h * SettlementsPerDay * expectedHoldDays;
        decimal basisTerm = alignedBasis >= 0m ? alignedBasis * 0.5m : alignedBasis;
        return expectedCarry + basisTerm - roundTripFeeRate;
    }

    /// <summary>
    /// Evaluates the bidirectional hysteretic funding-spread state machine for a single cross-venue pair.
    /// Direction convention: +1 = Short Venue A / Long Venue B (when fundingA > fundingB);
    /// -1 = Long Venue A / Short Venue B (when fundingB > fundingA).
    /// </summary>
    public static ArbDecision EvaluatePairStateMachine(
        bool isOpen,
        int currentDirection,
        bool isReady,
        bool inCooldown,
        int barsHeld,
        int consecutiveDecayBars,
        decimal entryAlignedBasis,
        decimal rawBasis,
        decimal fastSpreadEma,
        decimal slowSpreadEma,
        decimal entryMinFastSpread8h,
        decimal entryMinSlowSpread8h,
        decimal expectedHoldDays,
        decimal roundTripFeeRate,
        decimal minNetEdgeOverFees,
        decimal maxAdverseEntryBasis,
        decimal exitSpreadRate8h,
        int exitConfirmBars,
        decimal emergencyAdverseSpread8h,
        decimal maxAdverseBasisWiden,
        int minHoldBars)
    {
        if (isOpen && (currentDirection == 1 || currentDirection == -1))
        {
            decimal alignedFast = currentDirection * fastSpreadEma;
            decimal alignedSlow = currentDirection * slowSpreadEma;
            decimal alignedBasis = currentDirection * rawBasis;
            decimal conservative = Math.Min(alignedFast, alignedSlow);
            decimal apr = conservative * SettlementsPerYear;
            decimal expectedEdge = ComputeExpectedNetEdge(conservative, alignedBasis, expectedHoldDays, roundTripFeeRate);

            // 1. Immediate emergency stop on severe cross-venue basis divergence.
            if ((alignedBasis - entryAlignedBasis) <= -maxAdverseBasisWiden)
            {
                return new ArbDecision(ArbAction.ExitBasisBlowout, false, 0, conservative, apr, expectedEdge, alignedBasis);
            }

            // 2. Immediate emergency stop on sharp funding spread inversion.
            if (alignedFast <= emergencyAdverseSpread8h)
            {
                return new ArbDecision(ArbAction.ExitEmergencyInversion, false, 0, conservative, apr, expectedEdge, alignedBasis);
            }

            // 3. Hysteretic normal exit once min hold period has elapsed and fast spread decays persistently.
            if (barsHeld >= minHoldBars && alignedFast <= exitSpreadRate8h && consecutiveDecayBars >= exitConfirmBars)
            {
                return new ArbDecision(ArbAction.ExitSpreadDecay, false, 0, conservative, apr, expectedEdge, alignedBasis);
            }

            return new ArbDecision(ArbAction.HoldOpen, true, currentDirection, conservative, apr, expectedEdge, alignedBasis);
        }

        // Flat state: check bidirectional entry candidate (only when fast and slow spread agree in sign).
        int candidateDir = 0;
        if (fastSpreadEma > 0m && slowSpreadEma > 0m)
        {
            candidateDir = 1;
        }
        else if (fastSpreadEma < 0m && slowSpreadEma < 0m)
        {
            candidateDir = -1;
        }

        if (!isReady || inCooldown || candidateDir == 0)
        {
            decimal alignedBasisFlat = candidateDir != 0 ? candidateDir * rawBasis : 0m;
            decimal consFlat = candidateDir != 0
                ? Math.Min(candidateDir * fastSpreadEma, candidateDir * slowSpreadEma)
                : 0m;
            decimal edgeFlat = ComputeExpectedNetEdge(consFlat, alignedBasisFlat, expectedHoldDays, roundTripFeeRate);
            return new ArbDecision(ArbAction.HoldFlat, false, 0, consFlat, consFlat * SettlementsPerYear, edgeFlat, alignedBasisFlat);
        }

        decimal cFast = candidateDir * fastSpreadEma;
        decimal cSlow = candidateDir * slowSpreadEma;
        decimal cConservative = Math.Min(cFast, cSlow);
        decimal cAlignedBasis = candidateDir * rawBasis;
        decimal cEdge = ComputeExpectedNetEdge(cConservative, cAlignedBasis, expectedHoldDays, roundTripFeeRate);
        decimal cApr = cConservative * SettlementsPerYear;

        bool passFast = cFast >= entryMinFastSpread8h;
        bool passSlow = cSlow >= entryMinSlowSpread8h;
        bool passBasis = cAlignedBasis >= -maxAdverseEntryBasis;
        bool passEdge = cEdge >= minNetEdgeOverFees;

        if (passFast && passSlow && passBasis && passEdge)
        {
            ArbAction act = candidateDir == 1 ? ArbAction.EnterShortALongB : ArbAction.EnterLongAShortB;
            return new ArbDecision(act, true, candidateDir, cConservative, cApr, cEdge, cAlignedBasis);
        }

        return new ArbDecision(ArbAction.HoldFlat, false, 0, cConservative, cApr, cEdge, cAlignedBasis);
    }

    /// <summary>
    /// Computes the exact common base-unit quantity increment (LCM) shared by two venues with potentially
    /// different contract step sizes (e.g., OKX DOGE step = 10 vs Binance step = 1 -> 10;
    /// OKX BTC step = 0.0001 vs Binance step = 0.001 -> 0.001) using exact scaled integer arithmetic.
    /// </summary>
    public static decimal ComputeCommonStep(decimal stepA, decimal stepB)
    {
        if (stepA <= 0m && stepB <= 0m)
        {
            return 0m;
        }

        if (stepA <= 0m)
        {
            return stepB;
        }

        if (stepB <= 0m)
        {
            return stepA;
        }

        int scaleA = GetDecimalScale(stepA);
        int scaleB = GetDecimalScale(stepB);
        int maxScale = Math.Max(scaleA, scaleB);
        if (maxScale > 12)
        {
            return Math.Max(stepA, stepB);
        }

        decimal factor = Pow10(maxScale);
        decimal scaledA = decimal.Truncate(decimal.Round(stepA * factor, 0, MidpointRounding.AwayFromZero));
        decimal scaledB = decimal.Truncate(decimal.Round(stepB * factor, 0, MidpointRounding.AwayFromZero));

        if (scaledA <= 0m || scaledB <= 0m || scaledA > 1_000_000_000_000m || scaledB > 1_000_000_000_000m)
        {
            return Math.Max(stepA, stepB);
        }

        long a = (long)scaledA;
        long b = (long)scaledB;
        long g = Gcd(a, b);
        if (g <= 0L)
        {
            return Math.Max(stepA, stepB);
        }

        decimal lcm = ((decimal)(a / g)) * b;
        return lcm / factor;
    }

    /// <summary>
    /// Computes the largest equal base-unit quantity Q &lt;= targetNotional / referencePrice that is
    /// an exact integer multiple of both Venue A and Venue B SizeIncrements.
    /// </summary>
    public static decimal ComputeMatchedBaseQuantity(
        decimal targetSingleLegNotional,
        decimal referencePrice,
        decimal stepA,
        decimal stepB)
    {
        if (targetSingleLegNotional <= 0m || referencePrice <= 0m)
        {
            return 0m;
        }

        decimal commonStep = ComputeCommonStep(stepA, stepB);
        if (commonStep <= 0m)
        {
            return 0m;
        }

        decimal rawQty = targetSingleLegNotional / referencePrice;
        decimal steps = decimal.Floor(rawQty / commonStep);
        return steps > 0m ? steps * commonStep : 0m;
    }

    /// <summary>
    /// Computes a strictly non-crossing passive PostOnly limit price for bar T+1 execution.
    /// Buy limit is strictly &lt; close (at least 1 tick below); Sell limit is strictly &gt; close (at least 1 tick above).
    /// </summary>
    public static decimal ComputePassivePostOnlyPrice(
        decimal closePrice,
        decimal tickSize,
        bool isBuy,
        decimal offsetBps)
    {
        if (closePrice <= 0m || tickSize <= 0m)
        {
            return closePrice;
        }

        decimal offset = offsetBps > 0m ? (offsetBps / 10_000m) : 0m;
        if (isBuy)
        {
            decimal raw = closePrice * (1m - offset);
            decimal rounded = decimal.Floor(raw / tickSize) * tickSize;
            decimal maxAllowed = closePrice - tickSize;
            decimal candidate = Math.Min(rounded, maxAllowed);
            return candidate > 0m ? candidate : tickSize;
        }
        else
        {
            decimal raw = closePrice * (1m + offset);
            decimal rounded = decimal.Ceiling(raw / tickSize) * tickSize;
            decimal minAllowed = closePrice + tickSize;
            return Math.Max(rounded, minAllowed);
        }
    }

    /// <summary>
    /// Selects up to maxOpenPairs active slots (retaining open incumbents first to minimize churn,
    /// filling remaining slots by highest ExpectedNetEdge with deterministic ordinal tie-break)
    /// and allocates yield-proportional single-leg weights capped by per-pair and portfolio budgets.
    /// </summary>
    public static Dictionary<string, decimal> ComputeSlotTargetWeights(
        IReadOnlyList<ArbCandidate> candidates,
        int maxOpenPairs,
        decimal maxSinglePairWeight,
        decimal maxPortfolioSingleLegWeight,
        decimal exposureScale)
    {
        Dictionary<string, decimal> weights = new(candidates.Count, StringComparer.Ordinal);
        foreach (ArbCandidate c in candidates)
        {
            weights[c.PairName] = 0m;
        }

        if (maxOpenPairs <= 0 || exposureScale <= 0m || maxPortfolioSingleLegWeight <= 0m || maxSinglePairWeight <= 0m)
        {
            return weights;
        }

        List<ArbCandidate> selected = new();

        // 1. Keep incumbent open pairs that remain eligible (anti-churn).
        foreach (ArbCandidate c in candidates
            .Where(x => x.IsCurrentlyOpen && x.Eligible)
            .OrderByDescending(x => x.ExpectedNetEdge)
            .ThenBy(x => x.PairName, StringComparer.Ordinal))
        {
            if (selected.Count < maxOpenPairs)
            {
                selected.Add(c);
            }
        }

        // 2. Fill any free slots with top-ranked new eligible dislocations.
        foreach (ArbCandidate c in candidates
            .Where(x => !x.IsCurrentlyOpen && x.Eligible)
            .OrderByDescending(x => x.ExpectedNetEdge)
            .ThenBy(x => x.PairName, StringComparer.Ordinal))
        {
            if (selected.Count < maxOpenPairs)
            {
                selected.Add(c);
            }
        }

        if (selected.Count == 0)
        {
            return weights;
        }

        decimal budget = maxPortfolioSingleLegWeight * exposureScale;
        decimal perPairCap = maxSinglePairWeight * exposureScale;

        // Allocate strictly positive scores (with a small floor for held incumbents whose edge narrowed slightly).
        const decimal MinScoreFloor = 0.0001m;
        decimal[] scores = new decimal[selected.Count];
        decimal totalScore = 0m;
        for (int i = 0; i < selected.Count; i++)
        {
            scores[i] = selected[i].ExpectedNetEdge > MinScoreFloor ? selected[i].ExpectedNetEdge : MinScoreFloor;
            totalScore += scores[i];
        }

        if (totalScore <= 0m)
        {
            return weights;
        }

        // Iterative water-filling under perPairCap so leftover weight redistributes cleanly.
        bool[] capped = new bool[selected.Count];
        decimal[] allocated = new decimal[selected.Count];
        decimal remainingBudget = budget;

        for (int iter = 0; iter < selected.Count; iter++)
        {
            decimal activeScoreSum = 0m;
            for (int i = 0; i < selected.Count; i++)
            {
                if (!capped[i])
                {
                    activeScoreSum += scores[i];
                }
            }

            if (activeScoreSum <= 0m || remainingBudget <= 0m)
            {
                break;
            }

            bool anyNewlyCapped = false;
            for (int i = 0; i < selected.Count; i++)
            {
                if (capped[i])
                {
                    continue;
                }

                decimal share = remainingBudget * (scores[i] / activeScoreSum);
                if (share >= perPairCap)
                {
                    allocated[i] = perPairCap;
                    capped[i] = true;
                    remainingBudget -= perPairCap;
                    anyNewlyCapped = true;
                }
            }

            if (!anyNewlyCapped)
            {
                for (int i = 0; i < selected.Count; i++)
                {
                    if (!capped[i])
                    {
                        allocated[i] = remainingBudget * (scores[i] / activeScoreSum);
                    }
                }

                break;
            }
        }

        for (int i = 0; i < selected.Count; i++)
        {
            weights[selected[i].PairName] = allocated[i];
        }

        return weights;
    }

    /// <summary>
    /// Evaluates smooth drawdown hysteresis on combined dual-venue equity.
    /// </summary>
    public static DrawdownBrakeResult EvaluateDrawdownBrake(
        decimal currentEquity,
        decimal previousHighWaterMark,
        bool currentlyDefensive,
        decimal softLimit,
        decimal hardLimit,
        decimal recoveryLimit,
        decimal defensiveFloorScale)
    {
        decimal hwm = Math.Max(previousHighWaterMark, currentEquity);
        if (hwm <= 0m || currentEquity <= 0m)
        {
            return new DrawdownBrakeResult(hwm, 1m, defensiveFloorScale, true);
        }

        decimal drawdown = Math.Max(0m, (hwm - currentEquity) / hwm);
        bool defensive = currentlyDefensive;

        if (drawdown >= hardLimit)
        {
            defensive = true;
        }
        else if (defensive && drawdown <= recoveryLimit)
        {
            defensive = false;
        }

        if (defensive)
        {
            return new DrawdownBrakeResult(hwm, drawdown, defensiveFloorScale, true);
        }

        if (drawdown <= softLimit || hardLimit <= softLimit)
        {
            return new DrawdownBrakeResult(hwm, drawdown, 1m, false);
        }

        decimal progress = (drawdown - softLimit) / (hardLimit - softLimit);
        decimal scale = 1m - (progress * (1m - defensiveFloorScale));
        if (scale < defensiveFloorScale)
        {
            scale = defensiveFloorScale;
        }

        return new DrawdownBrakeResult(hwm, drawdown, scale, false);
    }

    /// <summary>
    /// Selects the highest-stress open pair to close when one siloed venue's margin health drops
    /// below MinVenueMarginHealth (chooses the pair with the most negative unrealized PnL on the stressed venue,
    /// falling back to largest notional and ordinal name tie-break).
    /// </summary>
    public static string? SelectStressedVenueVictim(
        IReadOnlyList<VenuePairExposure> openExposures,
        bool venueAStressed)
    {
        if (openExposures.Count == 0)
        {
            return null;
        }

        VenuePairExposure worst = openExposures[0];
        for (int i = 1; i < openExposures.Count; i++)
        {
            VenuePairExposure candidate = openExposures[i];
            decimal candPnl = venueAStressed ? candidate.VenueAUnrealizedPnl : candidate.VenueBUnrealizedPnl;
            decimal worstPnl = venueAStressed ? worst.VenueAUnrealizedPnl : worst.VenueBUnrealizedPnl;

            if (candPnl < worstPnl
                || (candPnl == worstPnl && candidate.SingleLegNotional > worst.SingleLegNotional)
                || (candPnl == worstPnl && candidate.SingleLegNotional == worst.SingleLegNotional
                    && string.Compare(candidate.PairName, worst.PairName, StringComparison.Ordinal) < 0))
            {
                worst = candidate;
            }
        }

        return worst.PairName;
    }

    private static int GetDecimalScale(decimal value)
    {
        decimal abs = Math.Abs(value);
        for (int s = 0; s <= 12; s++)
        {
            decimal scaled = abs * Pow10(s);
            if (scaled == decimal.Truncate(scaled))
            {
                return s;
            }
        }

        return 12;
    }

    private static decimal Pow10(int exp)
    {
        decimal res = 1m;
        for (int i = 0; i < exp; i++)
        {
            res *= 10m;
        }

        return res;
    }

    private static long Gcd(long a, long b)
    {
        a = Math.Abs(a);
        b = Math.Abs(b);
        while (b != 0L)
        {
            long t = a % b;
            a = b;
            b = t;
        }

        return a;
    }
}
