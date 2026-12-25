using Bytex.Core.Model.Identifiers;

namespace Newgodev.Strategies.CryptoPerpCrossSectional;

internal sealed record CrossSectionalAssetSnapshot(
    MarketKey MarketKey,
    bool IsReady,
    int CurrentDirection,
    decimal Close,
    decimal RawMomentumScore,
    decimal RealizedVol,
    decimal FundingEma,
    bool FundingReady);

internal readonly record struct MomentumStats(
    bool IsValid,
    decimal ShortReturn,
    decimal MediumReturn,
    decimal LongReturn,
    decimal RealizedVol,
    decimal VolAdjustedScore);

internal readonly record struct DrawdownBrakeResult(
    decimal HighWaterMark,
    decimal Drawdown,
    decimal ExposureScale,
    bool DefensiveMode);

/// <summary>
/// 100% pure-decimal quantitative engine for CryptoPerpCrossSectional.
/// Implements an institutional dollar-neutral crypto perpetual factor model (Liu, Tsyvinski &amp; Wu 2022 JF):
///   1) Multi-horizon volatility-adjusted log-return momentum (short / medium / structural horizons)
///   2) Cross-sectional Z-score standardization minus a contrarian perpetual funding-crowding penalty
///   3) Score hysteresis to suppress tie-flip commission churn
///   4) Strict zero-net-beta (dollar-neutral) inverse-volatility balanced Top-K / Bottom-K portfolio weights
///      with exact single-asset weight capping that preserves exact sum(weights) == 0
///   5) Smooth drawdown hysteresis exposure brake.
/// Zero IEEE-754 binary floating-point arithmetic is used anywhere for bit-for-bit cross-platform determinism.
/// </summary>
internal static class CrossSectionalFactorMath
{
    private const decimal Ln2 = 0.6931471805599453094172321215m;
    private const decimal Sqrt2 = 1.4142135623730950488016887242m;
    private const decimal InvSqrt2 = 0.7071067811865475244008443621m;
    private const decimal VolFloor = 1e-6m;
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
    /// Pure-decimal natural logarithm ln(x) for x &gt; 0 via binary range reduction and artanh Taylor series.
    /// </summary>
    public static decimal ComputeDecimalLn(decimal x)
    {
        if (x <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(x), "Logarithm input must be strictly positive.");
        }

        int k = 0;
        decimal m = x;
        while (m > Sqrt2)
        {
            m /= 2m;
            k++;
        }

        while (m < InvSqrt2)
        {
            m *= 2m;
            k--;
        }

        decimal u = (m - 1m) / (m + 1m);
        decimal u2 = u * u;
        decimal power = u;
        decimal sum = 0m;

        for (int j = 0; j < 20; j++)
        {
            decimal term = power / ((2 * j) + 1);
            sum += term;
            if (Math.Abs(term) <= 1e-22m)
            {
                break;
            }

            power *= u2;
        }

        return (2m * sum) + (k * Ln2);
    }

    /// <summary>
    /// Computes rolling per-bar log-return volatility and equal-weighted 3-horizon
    /// volatility-normalized momentum (information-ratio style) from a chronological log-price buffer.
    /// </summary>
    public static MomentumStats ComputeMultiHorizonMomentum(
        IReadOnlyList<decimal> logPrices,
        int shortLookback,
        int mediumLookback,
        int longLookback,
        int volWindow)
    {
        int needed = Math.Max(longLookback, volWindow) + 1;
        int n = logPrices.Count;
        if (n < needed || shortLookback < 1 || mediumLookback <= shortLookback || longLookback <= mediumLookback || volWindow < 2)
        {
            return default;
        }

        // Compute rolling per-bar log-return standard deviation over the trailing volWindow returns.
        decimal sumRet = 0m;
        int firstIdx = n - volWindow;
        for (int i = firstIdx; i < n; i++)
        {
            sumRet += logPrices[i] - logPrices[i - 1];
        }

        decimal meanRet = sumRet / volWindow;
        decimal sumSq = 0m;
        for (int i = firstIdx; i < n; i++)
        {
            decimal diff = (logPrices[i] - logPrices[i - 1]) - meanRet;
            sumSq += diff * diff;
        }

        decimal realizedVol = ComputeDecimalSqrt(sumSq / volWindow);
        if (realizedVol <= VolFloor)
        {
            return default;
        }

        decimal latest = logPrices[n - 1];
        decimal rShort = latest - logPrices[n - 1 - shortLookback];
        decimal rMed = latest - logPrices[n - 1 - mediumLookback];
        decimal rLong = latest - logPrices[n - 1 - longLookback];

        decimal zShort = rShort / (realizedVol * ComputeDecimalSqrt(shortLookback));
        decimal zMed = rMed / (realizedVol * ComputeDecimalSqrt(mediumLookback));
        decimal zLong = rLong / (realizedVol * ComputeDecimalSqrt(longLookback));
        decimal score = (zShort + zMed + zLong) / 3m;

        return new MomentumStats(
            IsValid: true,
            ShortReturn: rShort,
            MediumReturn: rMed,
            LongReturn: rLong,
            RealizedVol: realizedVol,
            VolAdjustedScore: score);
    }

    /// <summary>
    /// Computes strictly dollar-neutral (sum == 0) cross-sectional target weights across eligible perpetuals:
    ///   - Standardizes multi-horizon vol-adjusted momentum scores cross-sectionally (Z_mom)
    ///   - Standardizes 8h funding EMAs cross-sectionally (Z_fund) when funding dispersion exceeds minFundingDispersion
    ///   - Composite factor score S_i = Z_mom_i - fundingPenaltyWeight * Z_fund_i + crowdingGuard + incumbentHysteresis
    ///   - Selects Top-K longs and Bottom-K shorts with inverse-volatility balancing within each basket
    ///   - Enforces maxSingleAssetWeight symmetrically while preserving exact sum(weights) == 0.
    /// </summary>
    public static Dictionary<MarketKey, decimal> ComputeDollarNeutralWeights(
        IReadOnlyList<CrossSectionalAssetSnapshot> snapshots,
        int legsPerSide,
        decimal fundingPenaltyWeight,
        decimal minFundingDispersion,
        decimal maxLongFundingRate,
        decimal maxShortNegativeFundingRate,
        decimal extremeFundingPenaltyZ,
        decimal scoreHysteresis,
        decimal minMomentumSpread,
        decimal targetGrossExposure,
        decimal maxSingleAssetWeight,
        decimal exposureScale)
    {
        Dictionary<MarketKey, decimal> weights = new(snapshots.Count);
        List<CrossSectionalAssetSnapshot> eligible = new(snapshots.Count);

        for (int i = 0; i < snapshots.Count; i++)
        {
            CrossSectionalAssetSnapshot s = snapshots[i];
            weights[s.MarketKey] = 0m;
            if (s.IsReady && s.Close > 0m && s.RealizedVol > VolFloor)
            {
                eligible.Add(s);
            }
        }

        int k = Math.Min(legsPerSide, eligible.Count / 2);
        if (k < 1 || targetGrossExposure <= 0m || exposureScale <= 0m || maxSingleAssetWeight <= 0m)
        {
            return weights;
        }

        // Cross-sectional momentum mean, std, and dispersion check.
        decimal minMom = eligible[0].RawMomentumScore;
        decimal maxMom = eligible[0].RawMomentumScore;
        decimal sumMom = 0m;
        for (int i = 0; i < eligible.Count; i++)
        {
            decimal m = eligible[i].RawMomentumScore;
            sumMom += m;
            if (m < minMom) { minMom = m; }
            if (m > maxMom) { maxMom = m; }
        }

        if ((maxMom - minMom) < minMomentumSpread)
        {
            return weights;
        }

        decimal meanMom = sumMom / eligible.Count;
        decimal varMom = 0m;
        for (int i = 0; i < eligible.Count; i++)
        {
            decimal d = eligible[i].RawMomentumScore - meanMom;
            varMom += d * d;
        }

        decimal stdMom = ComputeDecimalSqrt(varMom / eligible.Count);
        if (stdMom <= StdFloor)
        {
            return weights;
        }

        // Cross-sectional funding mean and std (applied only when all eligible assets have funding history and meaningful dispersion).
        bool allFundingReady = eligible.All(e => e.FundingReady);
        decimal meanFund = 0m;
        decimal stdFund = 0m;
        if (allFundingReady && fundingPenaltyWeight > 0m)
        {
            decimal minF = eligible[0].FundingEma;
            decimal maxF = eligible[0].FundingEma;
            decimal sumF = 0m;
            for (int i = 0; i < eligible.Count; i++)
            {
                decimal f = eligible[i].FundingEma;
                sumF += f;
                if (f < minF) { minF = f; }
                if (f > maxF) { maxF = f; }
            }

            if ((maxF - minF) >= minFundingDispersion)
            {
                meanFund = sumF / eligible.Count;
                decimal varF = 0m;
                for (int i = 0; i < eligible.Count; i++)
                {
                    decimal df = eligible[i].FundingEma - meanFund;
                    varF += df * df;
                }

                stdFund = ComputeDecimalSqrt(varF / eligible.Count);
            }
        }

        // Compute composite factor score with contrarian funding penalty, extreme crowding guard, and incumbent hysteresis.
        List<(CrossSectionalAssetSnapshot Asset, decimal Score)> ranked = new(eligible.Count);
        for (int i = 0; i < eligible.Count; i++)
        {
            CrossSectionalAssetSnapshot a = eligible[i];
            decimal zMom = (a.RawMomentumScore - meanMom) / stdMom;
            decimal zFund = stdFund > StdFloor ? (a.FundingEma - meanFund) / stdFund : 0m;
            decimal composite = zMom - (fundingPenaltyWeight * zFund);

            if (a.FundingReady && extremeFundingPenaltyZ > 0m)
            {
                if (a.FundingEma > maxLongFundingRate)
                {
                    composite -= extremeFundingPenaltyZ;
                }
                else if (a.FundingEma < -maxShortNegativeFundingRate)
                {
                    composite += extremeFundingPenaltyZ;
                }
            }

            // Incumbent hysteresis prevents noisy flips on near-tie ranks.
            if (a.CurrentDirection > 0)
            {
                composite += scoreHysteresis;
            }
            else if (a.CurrentDirection < 0)
            {
                composite -= scoreHysteresis;
            }

            ranked.Add((a, composite));
        }

        // Deterministic sort descending by composite score, tie-breaking by MarketKey ordinal.
        ranked.Sort((x, y) =>
        {
            int cmp = y.Score.CompareTo(x.Score);
            return cmp != 0 ? cmp : string.Compare(x.Asset.MarketKey.Value, y.Asset.MarketKey.Value, StringComparison.Ordinal);
        });

        decimal sideBudget = (targetGrossExposure * exposureScale) / 2m;
        decimal[] longWeights = AllocateInverseVolSide(ranked, 0, k, sideBudget, maxSingleAssetWeight);
        decimal[] shortWeights = AllocateInverseVolSide(ranked, ranked.Count - k, k, sideBudget, maxSingleAssetWeight);

        // Enforce exact zero-sum dollar neutrality even if one side hit single-asset caps.
        decimal sumLong = 0m;
        for (int i = 0; i < k; i++) { sumLong += longWeights[i]; }
        decimal sumShort = 0m;
        for (int i = 0; i < k; i++) { sumShort += shortWeights[i]; }

        decimal balancedSide = Math.Min(sumLong, sumShort);
        if (balancedSide <= 0m)
        {
            return weights;
        }

        decimal longScale = sumLong > balancedSide ? balancedSide / sumLong : 1m;
        decimal shortScale = sumShort > balancedSide ? balancedSide / sumShort : 1m;

        for (int i = 0; i < k; i++)
        {
            weights[ranked[i].Asset.MarketKey] = longWeights[i] * longScale;
            weights[ranked[ranked.Count - k + i].Asset.MarketKey] = -(shortWeights[i] * shortScale);
        }

        return weights;
    }

    private static decimal[] AllocateInverseVolSide(
        List<(CrossSectionalAssetSnapshot Asset, decimal Score)> ranked,
        int startIndex,
        int count,
        decimal sideBudget,
        decimal maxSingleWeight)
    {
        decimal[] result = new decimal[count];
        decimal invVolSum = 0m;
        decimal[] invVols = new decimal[count];

        for (int i = 0; i < count; i++)
        {
            decimal inv = 1m / ranked[startIndex + i].Asset.RealizedVol;
            invVols[i] = inv;
            invVolSum += inv;
        }

        if (invVolSum <= 0m)
        {
            return result;
        }

        for (int i = 0; i < count; i++)
        {
            result[i] = Math.Min(maxSingleWeight, sideBudget * (invVols[i] / invVolSum));
        }

        // Redistribute capped surplus once to uncapped peers on the same side.
        decimal allocated = 0m;
        decimal uncappedInvVol = 0m;
        for (int i = 0; i < count; i++)
        {
            allocated += result[i];
            if (result[i] < maxSingleWeight)
            {
                uncappedInvVol += invVols[i];
            }
        }

        decimal surplus = sideBudget - allocated;
        if (surplus > 1e-12m && uncappedInvVol > 0m)
        {
            for (int i = 0; i < count; i++)
            {
                if (result[i] < maxSingleWeight)
                {
                    result[i] = Math.Min(maxSingleWeight, result[i] + (surplus * (invVols[i] / uncappedInvVol)));
                }
            }
        }

        return result;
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
}
