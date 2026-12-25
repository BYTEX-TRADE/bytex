namespace Newgodev.Strategies.SpotPerpCashCarry;

internal readonly record struct BasisStats(
    bool IsValid,
    decimal CurrentBasis,
    decimal RollingMean,
    decimal RollingStd,
    decimal ZScore);

internal enum CarryAction
{
    HoldFlat = 0,
    HoldOpen = 1,
    EnterCarry = 2,
    ExitNegativeFunding = 3,
    ExitEmergencyFunding = 4,
    ExitBasisBlowout = 5,
}

internal readonly record struct CarryDecision(
    CarryAction Action,
    bool ShouldBeOpen,
    decimal ConservativeFunding8h,
    decimal AnnualizedFundingApr,
    decimal ExpectedNetEdge,
    decimal CurrentBasis);

internal readonly record struct CarryCandidate(
    string PairName,
    bool Active,
    decimal NetYieldScore);

internal readonly record struct DrawdownBrakeResult(
    decimal HighWaterMark,
    decimal Drawdown,
    decimal ExposureScale,
    bool DefensiveMode);

/// <summary>
/// 100% pure-decimal quantitative engine for SpotPerpCashCarry.
/// Implements institutional delta-neutral Spot-Perpetual Cash-and-Carry Basis Arbitrage:
///   1) Dual-speed perpetual funding EWMA (fast exit detector + slow structural carry floor)
///   2) Synchronized Spot-Perp basis computation (P_perp - P_spot) / P_spot and rolling Z-score
///   3) Fee-amortized expected horizon net carry edge over conservative Spot+Perp round-trip taker fees
///   4) Hysteretic entry / sustained-negative-funding / emergency-inversion / basis-blowout state machine
///   5) Yield-proportional single-leg risk budgeting with exact base-unit delta matching (+Q Spot, -Q Perp)
///   6) Smooth drawdown hysteresis brake.
/// Zero IEEE-754 binary floating-point arithmetic is used anywhere for bit-for-bit determinism.
/// </summary>
internal static class CashCarryMath
{
    private const decimal SettlementsPerDay = 3m;
    private const decimal SettlementsPerYear = 1095m;
    private const decimal StdFloor = 1e-8m;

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
        for (int i = 0; i < 32; i++)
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
    /// Computes relative perpetual-over-spot basis: (perpPrice - spotPrice) / spotPrice.
    /// Positive = contango (perp richer than spot); Negative = backwardation (perp discounted vs spot).
    /// </summary>
    public static decimal ComputeBasis(decimal spotPrice, decimal perpPrice)
    {
        if (spotPrice <= 0m || perpPrice <= 0m)
        {
            return 0m;
        }

        return (perpPrice - spotPrice) / spotPrice;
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
            decimal d = basisHistory[i] - mean;
            sumSq += d * d;
        }

        decimal std = ComputeDecimalSqrt(sumSq / n);
        decimal current = basisHistory[n - 1];
        decimal z = std > StdFloor ? (current - mean) / std : 0m;
        return new BasisStats(true, current, mean, std, z);
    }

    /// <summary>
    /// Evaluates fee-amortized expected net edge over a target holding horizon:
    /// ExpectedNetEdge = (conservativeFunding8h * 3 * expectedHoldDays) + basisConvergenceCredit - roundTripFeeRate,
    /// where basisConvergenceCredit credits positive contango conservatively (capped at 0.5x basis to avoid overstating
    /// entry basis convergence) and penalizes full negative backwardation.
    /// </summary>
    public static decimal ComputeExpectedNetEdge(
        decimal conservativeFunding8h,
        decimal currentBasis,
        decimal expectedHoldDays,
        decimal roundTripFeeRate)
    {
        decimal expectedFundingIncome = conservativeFunding8h * SettlementsPerDay * expectedHoldDays;
        decimal basisCredit = currentBasis >= 0m ? currentBasis * 0.5m : currentBasis;
        return expectedFundingIncome + basisCredit - roundTripFeeRate;
    }

    /// <summary>
    /// Evaluates the hysteretic Spot+Perp Cash-and-Carry state machine for one coin.
    /// </summary>
    public static CarryDecision EvaluatePairStateMachine(
        bool isOpen,
        bool isReady,
        bool inCooldown,
        int barsHeld,
        int consecutiveNegativeBars,
        decimal entryBasis,
        decimal currentBasis,
        decimal fastFundingEma,
        decimal slowFundingEma,
        decimal entryMinFundingRate,
        decimal expectedHoldDays,
        decimal roundTripFeeRate,
        decimal minNetEdgeOverFees,
        decimal maxEntryBackwardation,
        decimal exitFundingRate,
        int exitConfirmBars,
        decimal emergencyNegativeFundingRate,
        decimal maxAdverseBasisWiden,
        int minHoldBars)
    {
        decimal conservativeFunding = Math.Min(fastFundingEma, slowFundingEma);
        decimal apr = conservativeFunding * SettlementsPerYear;
        decimal netEdge = ComputeExpectedNetEdge(conservativeFunding, currentBasis, expectedHoldDays, roundTripFeeRate);

        if (!isReady)
        {
            return new CarryDecision(
                isOpen ? CarryAction.HoldOpen : CarryAction.HoldFlat,
                isOpen,
                conservativeFunding,
                apr,
                netEdge,
                currentBasis);
        }

        if (isOpen)
        {
            // 1. Emergency funding inversion: exit immediately regardless of minHoldBars.
            if (fastFundingEma <= emergencyNegativeFundingRate)
            {
                return new CarryDecision(CarryAction.ExitEmergencyFunding, false, conservativeFunding, apr, netEdge, currentBasis);
            }

            // 2. Extreme perp contango blowout against short perp leg: exit immediately to protect margin.
            if (maxAdverseBasisWiden > 0m && (currentBasis - entryBasis) >= maxAdverseBasisWiden)
            {
                return new CarryDecision(CarryAction.ExitBasisBlowout, false, conservativeFunding, apr, netEdge, currentBasis);
            }

            // 3. Sustained negative funding exit after minimum hold period.
            if (barsHeld >= minHoldBars && fastFundingEma <= exitFundingRate && consecutiveNegativeBars >= exitConfirmBars)
            {
                return new CarryDecision(CarryAction.ExitNegativeFunding, false, conservativeFunding, apr, netEdge, currentBasis);
            }

            return new CarryDecision(CarryAction.HoldOpen, true, conservativeFunding, apr, netEdge, currentBasis);
        }

        // Flat: evaluate entry gates.
        if (inCooldown)
        {
            return new CarryDecision(CarryAction.HoldFlat, false, conservativeFunding, apr, netEdge, currentBasis);
        }

        if (fastFundingEma < entryMinFundingRate || slowFundingEma < entryMinFundingRate)
        {
            return new CarryDecision(CarryAction.HoldFlat, false, conservativeFunding, apr, netEdge, currentBasis);
        }

        if (currentBasis < -maxEntryBackwardation)
        {
            return new CarryDecision(CarryAction.HoldFlat, false, conservativeFunding, apr, netEdge, currentBasis);
        }

        if (netEdge < minNetEdgeOverFees)
        {
            return new CarryDecision(CarryAction.HoldFlat, false, conservativeFunding, apr, netEdge, currentBasis);
        }

        return new CarryDecision(CarryAction.EnterCarry, true, conservativeFunding, apr, netEdge, currentBasis);
    }

    /// <summary>
    /// Allocates single-leg equity weights across active cash-and-carry coins proportionally to their
    /// positive net yield score, enforcing single-pair and portfolio-wide caps scaled by drawdown brake.
    /// Each allocated weight w_i represents BOTH +w_i Long Spot AND -w_i Short Perp (gross = 2 * w_i).
    /// </summary>
    public static Dictionary<string, decimal> ComputeCarryAllocations(
        IReadOnlyList<CarryCandidate> candidates,
        decimal maxSinglePairSingleLegWeight,
        decimal maxPortfolioSingleLegWeight,
        decimal exposureScale)
    {
        Dictionary<string, decimal> result = new(candidates.Count, StringComparer.Ordinal);
        List<CarryCandidate> active = new(candidates.Count);

        for (int i = 0; i < candidates.Count; i++)
        {
            CarryCandidate c = candidates[i];
            result[c.PairName] = 0m;
            if (c.Active)
            {
                active.Add(c);
            }
        }

        if (active.Count == 0 || maxSinglePairSingleLegWeight <= 0m || maxPortfolioSingleLegWeight <= 0m || exposureScale <= 0m)
        {
            return result;
        }

        decimal totalBudget = maxPortfolioSingleLegWeight * exposureScale;
        decimal singleCap = Math.Min(maxSinglePairSingleLegWeight * exposureScale, totalBudget);

        // Floor positive yield score slightly above zero so an active hold with temporarily flat netEdge keeps minimum proportional share.
        const decimal ScoreFloor = 0.0005m;
        decimal[] scores = new decimal[active.Count];
        decimal scoreSum = 0m;
        for (int i = 0; i < active.Count; i++)
        {
            decimal s = Math.Max(ScoreFloor, active[i].NetYieldScore);
            scores[i] = s;
            scoreSum += s;
        }

        decimal[] allocs = new decimal[active.Count];
        decimal allocated = 0m;
        for (int i = 0; i < active.Count; i++)
        {
            allocs[i] = Math.Min(singleCap, totalBudget * (scores[i] / scoreSum));
            allocated += allocs[i];
        }

        // Iteratively redistribute any surplus from capped pairs to uncapped active peers.
        for (int pass = 0; pass < active.Count; pass++)
        {
            decimal surplus = totalBudget - allocated;
            if (surplus <= 1e-12m)
            {
                break;
            }

            decimal uncappedScoreSum = 0m;
            for (int i = 0; i < active.Count; i++)
            {
                if (allocs[i] < singleCap)
                {
                    uncappedScoreSum += scores[i];
                }
            }

            if (uncappedScoreSum <= 0m)
            {
                break;
            }

            decimal added = 0m;
            for (int i = 0; i < active.Count; i++)
            {
                if (allocs[i] < singleCap)
                {
                    decimal room = singleCap - allocs[i];
                    decimal inc = Math.Min(room, surplus * (scores[i] / uncappedScoreSum));
                    allocs[i] += inc;
                    added += inc;
                }
            }

            allocated += added;
            if (added <= 1e-12m)
            {
                break;
            }
        }

        for (int i = 0; i < active.Count; i++)
        {
            result[active[i].PairName] = allocs[i];
        }

        return result;
    }

    /// <summary>
    /// Computes an exact base-asset quantity aligned to the coarser size increment of Spot and Perp,
    /// guaranteeing Q_spot == Q_perp (strict zero base-unit delta).
    /// </summary>
    public static decimal ComputeMatchedBaseQuantity(
        decimal targetSingleLegNotional,
        decimal referencePrice,
        decimal spotSizeIncrement,
        decimal perpSizeIncrement)
    {
        if (targetSingleLegNotional <= 0m || referencePrice <= 0m || spotSizeIncrement <= 0m || perpSizeIncrement <= 0m)
        {
            return 0m;
        }

        decimal coarseStep = Math.Max(spotSizeIncrement, perpSizeIncrement);
        decimal fineStep = Math.Min(spotSizeIncrement, perpSizeIncrement);
        decimal rawQty = targetSingleLegNotional / referencePrice;
        decimal steps = Math.Floor(rawQty / coarseStep);
        if (steps <= 0m)
        {
            return 0m;
        }

        decimal candidate = steps * coarseStep;
        // Verify divisibility by fineStep (always true for decimal power-of-10 exchange lot sizes; fallback steps down if custom).
        if (candidate % fineStep != 0m)
        {
            decimal ratio = coarseStep / fineStep;
            if (ratio != Math.Truncate(ratio))
            {
                // Find smallest multiple of coarseStep divisible by fineStep (bounded).
                decimal lcm = coarseStep;
                for (int m = 2; m <= 100; m++)
                {
                    decimal test = coarseStep * m;
                    if (test % fineStep == 0m)
                    {
                        lcm = test;
                        break;
                    }
                }

                steps = Math.Floor(rawQty / lcm);
                candidate = steps > 0m ? steps * lcm : 0m;
            }
        }

        return candidate;
    }

    public static DrawdownBrakeResult EvaluateDrawdownBrake(
        decimal equity,
        decimal previousHighWaterMark,
        bool previouslyDefensive,
        decimal softDrawdownLimit,
        decimal hardDrawdownLimit,
        decimal recoveryDrawdownLimit,
        decimal defensiveFloorScale)
    {
        decimal hwm = Math.Max(previousHighWaterMark, equity);
        if (hwm <= 0m)
        {
            return new DrawdownBrakeResult(0m, 0m, 1m, false);
        }

        decimal dd = Math.Max(0m, (hwm - equity) / hwm);
        bool defensive = previouslyDefensive;
        if (dd >= hardDrawdownLimit)
        {
            defensive = true;
        }
        else if (defensive && dd <= recoveryDrawdownLimit)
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

        return new DrawdownBrakeResult(hwm, dd, scale, defensive);
    }
}
