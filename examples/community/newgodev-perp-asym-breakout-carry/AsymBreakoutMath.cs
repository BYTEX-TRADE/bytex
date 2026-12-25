namespace Newgodev.Strategies.PerpAsymBreakoutCarry;

internal readonly record struct FundingCrowdingStats(
    bool IsReady,
    decimal EmaRate,
    decimal RollingMean,
    decimal RollingStd,
    decimal ZScore);

internal enum BreakoutSignal
{
    None = 0,
    LongBreakout = 1,
    ShortBreakdown = -1,
}

internal enum PositionExitReason
{
    None = 0,
    StopLoss = 1,
    TrailingStop = 2,
    EmergencyFunding = 3,
    TrendFlip = 4,
}

internal readonly record struct EntryEvaluation(
    BreakoutSignal Signal,
    decimal InitialStopPrice,
    decimal InitialRiskPerUnit,
    decimal FundingRiskMultiplier,
    decimal BaseRiskPct);

internal readonly record struct ExitEvaluation(
    PositionExitReason Reason,
    decimal UpdatedStopPrice,
    decimal UpdatedPeakOrTrough,
    bool BreakevenLocked,
    bool ClimaxTrailTightened);

internal readonly record struct DrawdownBrakeResult(
    decimal HighWaterMark,
    decimal Drawdown,
    decimal ExposureScale,
    bool DefensiveMode);

/// <summary>
/// 100% pure-decimal quantitative engine for PerpAsymBreakoutCarry.
/// Combines asymmetric Long/Short volatility-buffered perpetual range breakouts with:
///   1) Macro dual-EMA trend alignment (fast EMA vs slow EMA and price vs slow EMA)
///   2) Completed-bar Donchian breakout + ATR noise buffer + anti-chase cap + bar close-conviction filter
///   3) ATR volatility-expansion cap to avoid entering after exhausted liquidation blow-offs
///   4) Perpetual 8h funding EMA + rolling Z-score crowding veto and positive-carry risk tilt
///   5) Asymmetric stop distances, fee-buffered breakeven lock, funding-climax dynamic trail tightening,
///      emergency adverse-funding exit, and smooth drawdown hysteresis brake.
/// Zero IEEE-754 binary floating-point arithmetic is used anywhere for bit-for-bit determinism.
/// </summary>
internal static class AsymBreakoutMath
{
    private const decimal StdFloor = 1e-9m;

    public static decimal UpdateEma(decimal? previous, decimal sample, int period)
    {
        if (period <= 1 || previous is not { } prev)
        {
            return sample;
        }

        decimal alpha = 2m / (period + 1m);
        return (alpha * sample) + ((1m - alpha) * prev);
    }

    public static decimal UpdateWilderAtr(decimal? previousAtr, decimal trueRange, int period)
    {
        if (period <= 1 || previousAtr is not { } prev)
        {
            return trueRange;
        }

        return ((prev * (period - 1m)) + trueRange) / period;
    }

    public static decimal ComputeTrueRange(decimal high, decimal low, decimal? previousClose)
    {
        decimal range = Math.Max(0m, high - low);
        if (previousClose is not { } prevClose || prevClose <= 0m)
        {
            return range;
        }

        decimal highGap = Math.Abs(high - prevClose);
        decimal lowGap = Math.Abs(low - prevClose);
        return Math.Max(range, Math.Max(highGap, lowGap));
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

    public static FundingCrowdingStats ComputeFundingCrowding(
        IReadOnlyList<decimal> history,
        decimal? emaRate,
        int minSamples)
    {
        int n = history.Count;
        if (emaRate is not { } ema || n < Math.Max(2, minSamples))
        {
            return default;
        }

        decimal sum = 0m;
        for (int i = 0; i < n; i++)
        {
            sum += history[i];
        }

        decimal mean = sum / n;
        decimal sumSq = 0m;
        for (int i = 0; i < n; i++)
        {
            decimal d = history[i] - mean;
            sumSq += d * d;
        }

        decimal std = ComputeDecimalSqrt(sumSq / n);
        decimal z = std > StdFloor ? (ema - mean) / std : 0m;
        return new FundingCrowdingStats(true, ema, mean, std, z);
    }

    /// <summary>
    /// Computes close conviction within the bar's [low, high] range:
    ///   - 1.0 = closed right at high (bullish conviction)
    ///   - 0.0 = closed right at low (bearish conviction)
    ///   - 0.5 = neutral / doji or flat bar.
    /// </summary>
    public static decimal ComputeCloseLocationValue(decimal high, decimal low, decimal close)
    {
        decimal span = high - low;
        if (span <= 0m)
        {
            return 0.5m;
        }

        return Math.Clamp((close - low) / span, 0m, 1m);
    }

    public static decimal ComputePriorHighestHigh(IReadOnlyList<decimal> priorHighs, int lookback)
    {
        int count = priorHighs.Count;
        int start = Math.Max(0, count - lookback);
        decimal max = decimal.MinValue;
        for (int i = start; i < count; i++)
        {
            if (priorHighs[i] > max)
            {
                max = priorHighs[i];
            }
        }

        return max == decimal.MinValue ? 0m : max;
    }

    public static decimal ComputePriorLowestLow(IReadOnlyList<decimal> priorLows, int lookback)
    {
        int count = priorLows.Count;
        int start = Math.Max(0, count - lookback);
        decimal min = decimal.MaxValue;
        for (int i = start; i < count; i++)
        {
            if (priorLows[i] < min)
            {
                min = priorLows[i];
            }
        }

        return min == decimal.MaxValue ? 0m : min;
    }

    /// <summary>
    /// Evaluates asymmetric Long/Short volatility-buffered breakout entry conditions with funding crowding gates
    /// and positive-carry sizing tilt. Prior highs/lows must EXCLUDE the current bar.
    /// </summary>
    public static EntryEvaluation EvaluateBreakoutEntry(
        decimal high,
        decimal low,
        decimal close,
        decimal fastEma,
        decimal slowEma,
        decimal atr,
        decimal baselineAtr,
        IReadOnlyList<decimal> priorHighs,
        IReadOnlyList<decimal> priorLows,
        in FundingCrowdingStats funding,
        int longLookback,
        int shortLookback,
        decimal entryAtrBuffer,
        decimal maxChaseAtr,
        decimal maxVolExpansionRatio,
        decimal minCloseConviction,
        decimal longStopAtrMult,
        decimal shortStopAtrMult,
        decimal longRiskPct,
        decimal shortRiskPct,
        decimal maxLongFundingRate,
        decimal maxLongFundingZ,
        decimal maxShortAdverseFundingRate,
        decimal minShortFundingZ,
        decimal mildCrowdingZ,
        decimal positiveCarryBonusMult,
        decimal mildCrowdingScaleMult,
        bool longInCooldown,
        bool shortInCooldown)
    {
        if (close <= 0m || atr <= 0m || fastEma <= 0m || slowEma <= 0m)
        {
            return default;
        }

        // Volatility blow-off filter: avoid entering when current ATR is already massively expanded vs baseline.
        if (baselineAtr > 0m && maxVolExpansionRatio > 0m && (atr / baselineAtr) > maxVolExpansionRatio)
        {
            return default;
        }

        decimal clv = ComputeCloseLocationValue(high, low, close);
        decimal buffer = entryAtrBuffer * atr;
        decimal maxChase = maxChaseAtr * atr;

        // 1. Long volatility-buffered breakout.
        if (!longInCooldown
            && priorHighs.Count >= longLookback
            && close > slowEma
            && fastEma > slowEma
            && clv >= minCloseConviction)
        {
            decimal priorHh = ComputePriorHighestHigh(priorHighs, longLookback);
            decimal trigger = priorHh + buffer;
            if (priorHh > 0m && close > trigger && (maxChaseAtr <= 0m || (close - priorHh) <= maxChase))
            {
                decimal carryMult = EvaluateFundingCarryGate(
                    side: 1,
                    funding,
                    maxLongFundingRate,
                    maxLongFundingZ,
                    maxShortAdverseFundingRate,
                    minShortFundingZ,
                    mildCrowdingZ,
                    positiveCarryBonusMult,
                    mildCrowdingScaleMult);

                if (carryMult > 0m)
                {
                    decimal riskPerUnit = longStopAtrMult * atr;
                    decimal stop = close - riskPerUnit;
                    if (stop > 0m && riskPerUnit > 0m)
                    {
                        return new EntryEvaluation(
                            BreakoutSignal.LongBreakout,
                            stop,
                            riskPerUnit,
                            carryMult,
                            longRiskPct);
                    }
                }
            }
        }

        // 2. Short asymmetric breakdown (faster lookback, tighter stop, squeeze-aware funding veto).
        if (!shortInCooldown
            && priorLows.Count >= shortLookback
            && close < slowEma
            && fastEma < slowEma
            && clv <= (1m - minCloseConviction))
        {
            decimal priorLl = ComputePriorLowestLow(priorLows, shortLookback);
            decimal trigger = priorLl - buffer;
            if (priorLl > 0m && close < trigger && (maxChaseAtr <= 0m || (priorLl - close) <= maxChase))
            {
                decimal carryMult = EvaluateFundingCarryGate(
                    side: -1,
                    funding,
                    maxLongFundingRate,
                    maxLongFundingZ,
                    maxShortAdverseFundingRate,
                    minShortFundingZ,
                    mildCrowdingZ,
                    positiveCarryBonusMult,
                    mildCrowdingScaleMult);

                if (carryMult > 0m)
                {
                    decimal riskPerUnit = shortStopAtrMult * atr;
                    decimal stop = close + riskPerUnit;
                    if (riskPerUnit > 0m)
                    {
                        return new EntryEvaluation(
                            BreakoutSignal.ShortBreakdown,
                            stop,
                            riskPerUnit,
                            carryMult,
                            shortRiskPct);
                    }
                }
            }
        }

        return default;
    }

    /// <summary>
    /// Evaluates perpetual funding crowding veto and carry sizing tilt.
    /// Returns 0m if entry is vetoed by crowded positioning / extreme adverse carry.
    /// </summary>
    public static decimal EvaluateFundingCarryGate(
        int side,
        in FundingCrowdingStats funding,
        decimal maxLongFundingRate,
        decimal maxLongFundingZ,
        decimal maxShortAdverseFundingRate,
        decimal minShortFundingZ,
        decimal mildCrowdingZ,
        decimal positiveCarryBonusMult,
        decimal mildCrowdingScaleMult)
    {
        if (!funding.IsReady || side == 0)
        {
            return 1m;
        }

        if (side > 0)
        {
            // Long pays positive funding. Veto euphorically crowded long regimes.
            if (funding.EmaRate > maxLongFundingRate || funding.ZScore > maxLongFundingZ)
            {
                return 0m;
            }

            if (funding.EmaRate < 0m)
            {
                // Earning positive carry on a short-squeeze breakout!
                return positiveCarryBonusMult;
            }

            if (funding.ZScore >= mildCrowdingZ)
            {
                return mildCrowdingScaleMult;
            }

            return 1m;
        }

        // Short pays negative funding. Veto crowded short-squeeze regimes.
        if (funding.EmaRate < -maxShortAdverseFundingRate || funding.ZScore < minShortFundingZ)
        {
            return 0m;
        }

        if (funding.EmaRate > 0m)
        {
            // Earning positive carry while riding a crowded-long breakdown!
            return positiveCarryBonusMult;
        }

        if (funding.ZScore <= -mildCrowdingZ)
        {
            return mildCrowdingScaleMult;
        }

        return 1m;
    }

    /// <summary>
    /// Evaluates open perpetual position exits with monotonic trailing stop, fee-buffered breakeven lock,
    /// funding-climax dynamic trail tightening, emergency adverse-funding stop, and slow-EMA trend flip exit.
    /// </summary>
    public static ExitEvaluation EvaluateOpenPositionExit(
        int side,
        decimal close,
        decimal entryPrice,
        decimal initialRiskPerUnit,
        decimal currentStopPrice,
        decimal currentPeakOrTrough,
        bool breakevenLocked,
        decimal atr,
        decimal slowEma,
        in FundingCrowdingStats funding,
        decimal breakevenTriggerR,
        decimal breakevenFeeBufferPct,
        decimal trailArmR,
        decimal longTrailAtrMult,
        decimal shortTrailAtrMult,
        decimal longClimaxFundingZ,
        decimal shortClimaxFundingZ,
        decimal longClimaxTrailAtrMult,
        decimal shortClimaxTrailAtrMult,
        decimal emergencyAdverseFundingRate,
        bool exitOnSlowEmaFlip)
    {
        if (side == 0 || entryPrice <= 0m || initialRiskPerUnit <= 0m)
        {
            return new ExitEvaluation(PositionExitReason.None, currentStopPrice, currentPeakOrTrough, breakevenLocked, false);
        }

        // 1. Emergency adverse funding bleed exit (always immediate).
        if (funding.IsReady && emergencyAdverseFundingRate > 0m)
        {
            decimal adverseCarry = side > 0 ? funding.EmaRate : -funding.EmaRate;
            if (adverseCarry >= emergencyAdverseFundingRate)
            {
                return new ExitEvaluation(PositionExitReason.EmergencyFunding, currentStopPrice, currentPeakOrTrough, breakevenLocked, false);
            }
        }

        decimal stop = currentStopPrice;
        decimal extreme = currentPeakOrTrough > 0m ? currentPeakOrTrough : entryPrice;
        bool beLocked = breakevenLocked;
        bool climaxTightened = false;

        if (side > 0)
        {
            // Check stop hit on bar close BEFORE ratcheting stop forward.
            if (stop > 0m && close <= stop)
            {
                PositionExitReason reason = stop > entryPrice ? PositionExitReason.TrailingStop : PositionExitReason.StopLoss;
                return new ExitEvaluation(reason, stop, extreme, beLocked, false);
            }

            if (exitOnSlowEmaFlip && slowEma > 0m && close < slowEma)
            {
                return new ExitEvaluation(PositionExitReason.TrendFlip, stop, extreme, beLocked, false);
            }

            if (close > extreme)
            {
                extreme = close;
            }

            decimal gainR = (extreme - entryPrice) / initialRiskPerUnit;
            if (!beLocked && gainR >= breakevenTriggerR)
            {
                decimal beStop = entryPrice * (1m + breakevenFeeBufferPct);
                if (beStop > stop)
                {
                    stop = beStop;
                }

                beLocked = true;
            }

            if (atr > 0m && gainR >= trailArmR)
            {
                decimal mult = longTrailAtrMult;
                if (funding.IsReady && funding.ZScore >= longClimaxFundingZ)
                {
                    mult = Math.Min(mult, longClimaxTrailAtrMult);
                    climaxTightened = true;
                }

                decimal candidate = extreme - (mult * atr);
                if (candidate > stop)
                {
                    stop = candidate;
                }
            }

            return new ExitEvaluation(PositionExitReason.None, stop, extreme, beLocked, climaxTightened);
        }

        // Short position management.
        if (stop > 0m && close >= stop)
        {
            PositionExitReason reason = stop < entryPrice ? PositionExitReason.TrailingStop : PositionExitReason.StopLoss;
            return new ExitEvaluation(reason, stop, extreme, beLocked, false);
        }

        if (exitOnSlowEmaFlip && slowEma > 0m && close > slowEma)
        {
            return new ExitEvaluation(PositionExitReason.TrendFlip, stop, extreme, beLocked, false);
        }

        if (close < extreme)
        {
            extreme = close;
        }

        decimal shortGainR = (entryPrice - extreme) / initialRiskPerUnit;
        if (!beLocked && shortGainR >= breakevenTriggerR)
        {
            decimal beStop = entryPrice * (1m - breakevenFeeBufferPct);
            if (stop <= 0m || beStop < stop)
            {
                stop = beStop;
            }

            beLocked = true;
        }

        if (atr > 0m && shortGainR >= trailArmR)
        {
            decimal mult = shortTrailAtrMult;
            if (funding.IsReady && funding.ZScore <= shortClimaxFundingZ)
            {
                mult = Math.Min(mult, shortClimaxTrailAtrMult);
                climaxTightened = true;
            }

            decimal candidate = extreme + (mult * atr);
            if (stop <= 0m || candidate < stop)
            {
                stop = candidate;
            }
        }

        return new ExitEvaluation(PositionExitReason.None, stop, extreme, beLocked, climaxTightened);
    }

    /// <summary>
    /// Computes risk-normalized target notional weight for a breakout entry,
    /// capped by single-asset max weight and scaled by funding-carry tilt and drawdown brake.
    /// </summary>
    public static decimal ComputeTargetPositionWeight(
        decimal entryPrice,
        decimal initialRiskPerUnit,
        decimal baseRiskPct,
        decimal fundingRiskMultiplier,
        decimal drawdownScale,
        decimal maxSingleAssetWeight)
    {
        if (entryPrice <= 0m || initialRiskPerUnit <= 0m || baseRiskPct <= 0m || fundingRiskMultiplier <= 0m || drawdownScale <= 0m || maxSingleAssetWeight <= 0m)
        {
            return 0m;
        }

        decimal stopPct = initialRiskPerUnit / entryPrice;
        if (stopPct <= 0m)
        {
            return 0m;
        }

        decimal effectiveRisk = baseRiskPct * fundingRiskMultiplier * drawdownScale;
        decimal rawWeight = effectiveRisk / stopPct;
        decimal cap = maxSingleAssetWeight * drawdownScale;
        return Math.Clamp(rawWeight, 0m, cap);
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
