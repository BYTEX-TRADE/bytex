using Bytex.Core.Model.Identifiers;

namespace Newgodev.Strategies.SpotCoreCrisisHedge;

internal enum HedgeRegime
{
    CalmUnhedged = 0,
    BullCarryOverlay = 1,
    SystemicStressShield = 2,
    BearCrisisAlpha = 3,
}

internal readonly record struct SpotAssetMetrics(
    bool IsValid,
    decimal FastVol,
    decimal SlowVol,
    decimal EffectiveAnnVol,
    decimal VolRatio,
    decimal ShortTrendZ,
    decimal LongTrendZ,
    decimal CompositeTrendZ);

internal readonly record struct SystemicStressResult(
    bool IsValid,
    decimal AvgVolRatio,
    decimal AvgPairwiseCorrelation,
    decimal VolStress,
    decimal CorrStress,
    decimal StressScore,
    bool CrisisLatched);

internal readonly record struct PerpOverlayResult(
    HedgeRegime Regime,
    decimal PortfolioBetaFraction,
    decimal EffectiveHedgeRatio,
    decimal TargetTotalShortWeight,
    decimal TargetBtcShortWeight,
    decimal TargetEthShortWeight,
    decimal BtcShare,
    bool EmergencyShortFunding);

internal readonly record struct DrawdownBrakeResult(
    decimal HighWaterMark,
    decimal Drawdown,
    decimal ExposureScale,
    bool DefensiveMode);

internal sealed record SpotCoreSnapshot(
    MarketKey MarketKey,
    bool IsReady,
    bool CurrentlyHeld,
    decimal Close,
    decimal BenchmarkWeight,
    SpotAssetMetrics Metrics,
    decimal BetaToBenchmark);

internal sealed record CrisisHedgeRules
{
    public decimal TrendEntryZ { get; init; } = 0.40m;

    public decimal TrendFullZ { get; init; } = 1.40m;

    public decimal TrendExitZ { get; init; } = 0.05m;

    public decimal TargetSpotAssetAnnVol { get; init; } = 0.16m;

    public decimal MaxSingleSpotWeight { get; init; } = 0.25m;

    public decimal MaxTotalSpotWeight { get; init; } = 0.60m;

    public decimal VolStressStart { get; init; } = 1.20m;

    public decimal VolStressFull { get; init; } = 1.70m;

    public decimal CorrStressStart { get; init; } = 0.72m;

    public decimal CorrStressFull { get; init; } = 0.88m;

    public decimal CrisisLatchEnter { get; init; } = 0.85m;

    public decimal CrisisLatchExit { get; init; } = 0.40m;

    public decimal CarryMinFunding8h { get; init; } = 0.00008m;

    public decimal CarryFullFunding8h { get; init; } = 0.00025m;

    public decimal CarryHedgeMin { get; init; } = 0.20m;

    public decimal CarryHedgeMax { get; init; } = 0.40m;

    public decimal StressHedgeMaxRatio { get; init; } = 1.00m;

    public decimal CrisisAlphaTrendThreshold { get; init; } = -0.55m;

    public decimal TargetCrisisAnnVol { get; init; } = 0.10m;

    public decimal MinCrisisShortWeight { get; init; } = 0.10m;

    public decimal MaxCrisisShortWeight { get; init; } = 0.25m;

    public decimal MaxShortAdverseFunding8h { get; init; } = 0.00025m;

    public decimal EmergencyShortFunding8h { get; init; } = 0.00050m;

    public decimal BaseBtcHedgeShare { get; init; } = 0.60m;

    public decimal MaxFundingTiltShare { get; init; } = 0.15m;

    public decimal FundingTiltScale { get; init; } = 500m;

    public decimal MaxTotalPerpShortWeight { get; init; } = 0.65m;
}

/// <summary>
/// Pure-decimal quantitative engine for SpotCoreCrisisHedge.
/// Implements:
///   1) Composite close-to-close + Parkinson range realized volatility and dual-horizon Spot momentum
///   2) Volatility-targeted 4-major Spot core allocation with wide anti-churn hysteresis
///   3) Exact 6-pair cross-asset Pearson correlation absorption ratio and rolling OLS benchmark betas
///   4) Three-regime dynamic perpetual beta hedger (Bull Carry-Overlay / Systemic Stress Shield / Bear Crisis-Alpha)
///   5) Funding-tilted BTC/ETH perp allocation, isolated margin-wallet liquidation ceiling, and drawdown brake.
/// Strictly uses System.Decimal arithmetic for bit-for-bit deterministic execution across platforms.
/// </summary>
internal static class CrisisHedgeMath
{
    private const decimal Ln2 = 0.6931471805599453094172321215m;
    private const decimal FourLn2 = 2.7725887222397812376689284858m;
    private const decimal Sqrt2 = 1.4142135623730950488016887242m;
    private const decimal InvSqrt2 = 0.7071067811865475244008443621m;
    private const decimal VolFloor = 1e-6m;
    private const decimal VarFloor = 1e-12m;
    private const decimal AnnVolFloor = 0.10m;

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

        for (int j = 0; j < 22; j++)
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

    public static decimal ComputeSafeLogRange(decimal high, decimal low)
    {
        if (high <= low || low <= 0m)
        {
            return 0m;
        }

        return ComputeDecimalLn(high / low);
    }

    public static SpotAssetMetrics ComputeSpotAssetMetrics(
        IReadOnlyList<decimal> logCloses,
        IReadOnlyList<decimal> logRanges,
        int fastVolWindow,
        int slowVolWindow,
        int shortTrendBars,
        int longTrendBars,
        decimal barsPerYear,
        decimal parkinsonWeight)
    {
        if (logCloses.Count != logRanges.Count
            || fastVolWindow < 2
            || slowVolWindow <= fastVolWindow
            || shortTrendBars < 1
            || longTrendBars <= shortTrendBars
            || barsPerYear <= 0m
            || parkinsonWeight < 0m
            || parkinsonWeight > 1m)
        {
            return default;
        }

        int needed = Math.Max(slowVolWindow, longTrendBars) + 1;
        int n = logCloses.Count;
        if (n < needed)
        {
            return default;
        }

        decimal fastVol = ComputeCompositeVol(logCloses, logRanges, fastVolWindow, parkinsonWeight);
        decimal slowVol = ComputeCompositeVol(logCloses, logRanges, slowVolWindow, parkinsonWeight);
        if (fastVol <= VolFloor || slowVol <= VolFloor)
        {
            return default;
        }

        decimal annFactor = ComputeDecimalSqrt(barsPerYear);
        decimal effectiveAnnVol = Math.Max(AnnVolFloor, Math.Max(fastVol, slowVol) * annFactor);
        decimal volRatio = fastVol / slowVol;

        decimal latest = logCloses[n - 1];
        decimal rShort = latest - logCloses[n - 1 - shortTrendBars];
        decimal rLong = latest - logCloses[n - 1 - longTrendBars];

        decimal zShort = rShort / (slowVol * ComputeDecimalSqrt(shortTrendBars));
        decimal zLong = rLong / (slowVol * ComputeDecimalSqrt(longTrendBars));
        decimal composite = (0.50m * zShort) + (0.50m * zLong);

        return new SpotAssetMetrics(
            IsValid: true,
            FastVol: fastVol,
            SlowVol: slowVol,
            EffectiveAnnVol: effectiveAnnVol,
            VolRatio: volRatio,
            ShortTrendZ: zShort,
            LongTrendZ: zLong,
            CompositeTrendZ: composite);
    }

    private static decimal ComputeCompositeVol(
        IReadOnlyList<decimal> logCloses,
        IReadOnlyList<decimal> logRanges,
        int window,
        decimal parkinsonWeight)
    {
        int n = logCloses.Count;
        int firstIdx = n - window;

        decimal sumRet = 0m;
        decimal sumRangeSq = 0m;
        for (int i = firstIdx; i < n; i++)
        {
            sumRet += logCloses[i] - logCloses[i - 1];
            decimal hl = logRanges[i];
            sumRangeSq += hl * hl;
        }

        decimal meanRet = sumRet / window;
        decimal sumSq = 0m;
        for (int i = firstIdx; i < n; i++)
        {
            decimal diff = (logCloses[i] - logCloses[i - 1]) - meanRet;
            sumSq += diff * diff;
        }

        decimal varCc = sumSq / window;
        decimal varPark = (sumRangeSq / window) / FourLn2;
        decimal compVar = ((1m - parkinsonWeight) * varCc) + (parkinsonWeight * varPark);
        return ComputeDecimalSqrt(compVar);
    }

    /// <summary>
    /// Computes the exact average pairwise Pearson log-return correlation across all asset pairs
    /// over the trailing window (correlation absorption ratio proxy).
    /// </summary>
    public static (bool IsValid, decimal AvgCorrelation) ComputeAveragePairwiseCorrelation(
        IReadOnlyList<IReadOnlyList<decimal>> assetLogCloses,
        int window)
    {
        if (assetLogCloses.Count < 2 || window < 4)
        {
            return (false, 0m);
        }

        List<decimal[]> returnsList = new(assetLogCloses.Count);
        for (int a = 0; a < assetLogCloses.Count; a++)
        {
            IReadOnlyList<decimal> series = assetLogCloses[a];
            if (series.Count < window + 1)
            {
                return (false, 0m);
            }

            decimal[] rets = new decimal[window];
            int start = series.Count - window;
            for (int i = 0; i < window; i++)
            {
                rets[i] = series[start + i] - series[start + i - 1];
            }

            returnsList.Add(rets);
        }

        decimal sumCorr = 0m;
        int validPairs = 0;
        for (int a = 0; a < returnsList.Count; a++)
        {
            for (int b = a + 1; b < returnsList.Count; b++)
            {
                decimal? corr = ComputePearsonCorrelation(returnsList[a], returnsList[b]);
                if (corr.HasValue)
                {
                    sumCorr += corr.Value;
                    validPairs++;
                }
            }
        }

        return validPairs > 0 ? (true, sumCorr / validPairs) : (false, 0m);
    }

    public static decimal? ComputePearsonCorrelation(IReadOnlyList<decimal> x, IReadOnlyList<decimal> y)
    {
        if (x.Count != y.Count || x.Count < 3)
        {
            return null;
        }

        int n = x.Count;
        decimal meanX = 0m;
        decimal meanY = 0m;
        for (int i = 0; i < n; i++)
        {
            meanX += x[i];
            meanY += y[i];
        }

        meanX /= n;
        meanY /= n;

        decimal cov = 0m;
        decimal varX = 0m;
        decimal varY = 0m;
        for (int i = 0; i < n; i++)
        {
            decimal dx = x[i] - meanX;
            decimal dy = y[i] - meanY;
            cov += dx * dy;
            varX += dx * dx;
            varY += dy * dy;
        }

        if (varX <= VarFloor || varY <= VarFloor)
        {
            return null;
        }

        decimal denom = ComputeDecimalSqrt(varX) * ComputeDecimalSqrt(varY);
        if (denom <= VarFloor)
        {
            return null;
        }

        return Math.Clamp(cov / denom, -1m, 1m);
    }

    public static decimal[]? ComputeBenchmarkReturns(
        IReadOnlyList<(IReadOnlyList<decimal> LogCloses, decimal Weight)> components,
        int window)
    {
        if (window < 4)
        {
            return null;
        }

        decimal weightSum = 0m;
        for (int i = 0; i < components.Count; i++)
        {
            if (components[i].Weight > 0m)
            {
                if (components[i].LogCloses.Count < window + 1)
                {
                    return null;
                }

                weightSum += components[i].Weight;
            }
        }

        if (weightSum <= 0m)
        {
            return null;
        }

        decimal[] bench = new decimal[window];
        for (int c = 0; c < components.Count; c++)
        {
            decimal w = components[c].Weight;
            if (w <= 0m)
            {
                continue;
            }

            decimal normW = w / weightSum;
            IReadOnlyList<decimal> series = components[c].LogCloses;
            int start = series.Count - window;
            for (int i = 0; i < window; i++)
            {
                bench[i] += normW * (series[start + i] - series[start + i - 1]);
            }
        }

        return bench;
    }

    public static decimal ComputeRollingBeta(
        IReadOnlyList<decimal> assetLogCloses,
        IReadOnlyList<decimal> benchmarkReturns,
        decimal minBeta,
        decimal maxBeta)
    {
        int window = benchmarkReturns.Count;
        if (window < 4 || assetLogCloses.Count < window + 1)
        {
            return Math.Clamp(1m, minBeta, maxBeta);
        }

        int start = assetLogCloses.Count - window;
        decimal meanAsset = 0m;
        decimal meanBench = 0m;
        for (int i = 0; i < window; i++)
        {
            meanAsset += assetLogCloses[start + i] - assetLogCloses[start + i - 1];
            meanBench += benchmarkReturns[i];
        }

        meanAsset /= window;
        meanBench /= window;

        decimal cov = 0m;
        decimal varBench = 0m;
        for (int i = 0; i < window; i++)
        {
            decimal da = (assetLogCloses[start + i] - assetLogCloses[start + i - 1]) - meanAsset;
            decimal db = benchmarkReturns[i] - meanBench;
            cov += da * db;
            varBench += db * db;
        }

        if (varBench <= VarFloor)
        {
            return Math.Clamp(1m, minBeta, maxBeta);
        }

        return Math.Clamp(cov / varBench, minBeta, maxBeta);
    }

    public static SystemicStressResult EvaluateSystemicStress(
        IReadOnlyList<decimal> volRatios,
        bool corrValid,
        decimal avgPairwiseCorr,
        bool previouslyLatched,
        CrisisHedgeRules rules)
    {
        if (volRatios.Count == 0)
        {
            return new SystemicStressResult(false, 0m, 0m, 0m, 0m, 0m, previouslyLatched);
        }

        decimal sumVr = 0m;
        for (int i = 0; i < volRatios.Count; i++)
        {
            sumVr += volRatios[i];
        }

        decimal avgVr = sumVr / volRatios.Count;
        decimal volSpan = rules.VolStressFull - rules.VolStressStart;
        decimal volStress = volSpan > 0m
            ? Math.Clamp((avgVr - rules.VolStressStart) / volSpan, 0m, 1m)
            : (avgVr >= rules.VolStressFull ? 1m : 0m);

        decimal corrStress = 0m;
        if (corrValid)
        {
            decimal corrSpan = rules.CorrStressFull - rules.CorrStressStart;
            corrStress = corrSpan > 0m
                ? Math.Clamp((avgPairwiseCorr - rules.CorrStressStart) / corrSpan, 0m, 1m)
                : (avgPairwiseCorr >= rules.CorrStressFull ? 1m : 0m);
        }

        decimal rawStress = Math.Max(volStress, corrStress);
        bool latched = previouslyLatched;
        if (rawStress >= rules.CrisisLatchEnter)
        {
            latched = true;
        }
        else if (latched && rawStress <= rules.CrisisLatchExit)
        {
            latched = false;
        }

        decimal effectiveStress = latched ? Math.Max(rawStress, rules.CrisisLatchEnter) : rawStress;
        return new SystemicStressResult(
            IsValid: true,
            AvgVolRatio: avgVr,
            AvgPairwiseCorrelation: avgPairwiseCorr,
            VolStress: volStress,
            CorrStress: corrStress,
            StressScore: effectiveStress,
            CrisisLatched: latched);
    }

    /// <summary>
    /// Computes volatility-targeted Spot core target weights (fractions of total combined equity)
    /// across the 4 Spot majors with hysteretic trend conviction and hard cash-wallet capping.
    /// </summary>
    public static Dictionary<MarketKey, decimal> ComputeSpotCoreWeights(
        IReadOnlyList<SpotCoreSnapshot> snapshots,
        decimal drawdownScale,
        CrisisHedgeRules rules)
    {
        Dictionary<MarketKey, decimal> weights = new(snapshots.Count);
        for (int i = 0; i < snapshots.Count; i++)
        {
            weights[snapshots[i].MarketKey] = 0m;
        }

        if (drawdownScale <= 0m || rules.MaxTotalSpotWeight <= 0m || rules.MaxSingleSpotWeight <= 0m)
        {
            return weights;
        }

        decimal sumWeights = 0m;
        decimal rampSpan = rules.TrendFullZ - rules.TrendEntryZ;
        for (int i = 0; i < snapshots.Count; i++)
        {
            SpotCoreSnapshot s = snapshots[i];
            if (!s.IsReady || !s.Metrics.IsValid || s.Close <= 0m)
            {
                continue;
            }

            decimal t = s.Metrics.CompositeTrendZ;
            decimal conviction;
            if (s.CurrentlyHeld)
            {
                if (t < rules.TrendExitZ)
                {
                    conviction = 0m;
                }
                else if (t >= rules.TrendFullZ)
                {
                    conviction = 1m;
                }
                else
                {
                    decimal holdSpan = rules.TrendFullZ - rules.TrendExitZ;
                    conviction = holdSpan > 0m ? Math.Clamp((t - rules.TrendExitZ) / holdSpan, 0.25m, 1m) : 1m;
                }
            }
            else
            {
                if (t < rules.TrendEntryZ)
                {
                    conviction = 0m;
                }
                else if (t >= rules.TrendFullZ)
                {
                    conviction = 1m;
                }
                else
                {
                    conviction = rampSpan > 0m ? Math.Clamp((t - rules.TrendEntryZ) / rampSpan, 0.25m, 1m) : 1m;
                }
            }

            if (conviction <= 0m)
            {
                continue;
            }

            decimal volTarget = rules.TargetSpotAssetAnnVol / Math.Max(AnnVolFloor, s.Metrics.EffectiveAnnVol);
            decimal raw = Math.Min(rules.MaxSingleSpotWeight, conviction * volTarget) * drawdownScale;
            weights[s.MarketKey] = raw;
            sumWeights += raw;
        }

        decimal cap = rules.MaxTotalSpotWeight * drawdownScale;
        if (sumWeights > cap && sumWeights > 0m)
        {
            decimal scale = cap / sumWeights;
            foreach (MarketKey key in weights.Keys.ToList())
            {
                weights[key] *= scale;
            }
        }

        return weights;
    }

    /// <summary>
    /// Computes the three-regime dynamic perpetual short overlay (Bull Carry-Overlay, Systemic Stress Shield,
    /// or Bear Crisis-Alpha) split between BTCUSDT-PERP and ETHUSDT-PERP with funding tilt and squeeze vetoes.
    /// Returned short weights are non-negative magnitudes (applied as short positions on PerpVenue).
    /// </summary>
    public static PerpOverlayResult ComputePerpOverlay(
        IReadOnlyList<SpotCoreSnapshot> spotSnapshots,
        IReadOnlyDictionary<MarketKey, decimal> liveSpotWeights,
        SystemicStressResult stress,
        decimal btcTrendZ,
        decimal ethTrendZ,
        decimal benchmarkAnnVol,
        decimal btcFundingEma,
        bool btcFundingReady,
        decimal ethFundingEma,
        bool ethFundingReady,
        decimal drawdownScale,
        CrisisHedgeRules rules)
    {
        decimal spotSum = 0m;
        decimal portBeta = 0m;
        for (int i = 0; i < spotSnapshots.Count; i++)
        {
            SpotCoreSnapshot s = spotSnapshots[i];
            if (liveSpotWeights.TryGetValue(s.MarketKey, out decimal w) && w > 0m)
            {
                spotSum += w;
                portBeta += w * s.BetaToBenchmark;
            }
        }

        bool fundingReady = btcFundingReady || ethFundingReady;
        decimal fBtc = btcFundingReady ? btcFundingEma : 0m;
        decimal fEth = ethFundingReady ? ethFundingEma : 0m;
        decimal benchFunding = (btcFundingReady && ethFundingReady)
            ? (rules.BaseBtcHedgeShare * fBtc) + ((1m - rules.BaseBtcHedgeShare) * fEth)
            : (btcFundingReady ? fBtc : fEth);

        bool emergencyShortFunding = fundingReady && benchFunding < -rules.EmergencyShortFunding8h;

        // Funding-tilted BTC/ETH split favoring whichever perpetual pays better carry to shorts.
        decimal tilt = (btcFundingReady && ethFundingReady)
            ? Math.Clamp((fBtc - fEth) * rules.FundingTiltScale, -rules.MaxFundingTiltShare, rules.MaxFundingTiltShare)
            : 0m;
        decimal btcShare = Math.Clamp(rules.BaseBtcHedgeShare + tilt, 0.25m, 0.85m);

        // Regime 3: Confirmed Bear Crisis-Alpha when Spot core stepped largely into cash and both benchmarks trend down.
        bool confirmedBear = spotSum <= 0.10m
            && btcTrendZ <= rules.CrisisAlphaTrendThreshold
            && ethTrendZ <= rules.CrisisAlphaTrendThreshold;

        if (confirmedBear && rules.MaxCrisisShortWeight > 0m && drawdownScale > 0m)
        {
            // Short-squeeze funding veto protects Crisis-Alpha shorts when perp funding goes deeply negative.
            bool squeezeVeto = fundingReady && benchFunding < -rules.MaxShortAdverseFunding8h;
            if (!squeezeVeto && !emergencyShortFunding)
            {
                decimal volSized = rules.TargetCrisisAnnVol / Math.Max(AnnVolFloor, benchmarkAnnVol);
                decimal crisisShort = Math.Clamp(volSized, rules.MinCrisisShortWeight, rules.MaxCrisisShortWeight) * drawdownScale;
                crisisShort = Math.Min(crisisShort, rules.MaxTotalPerpShortWeight);
                return new PerpOverlayResult(
                    Regime: HedgeRegime.BearCrisisAlpha,
                    PortfolioBetaFraction: portBeta,
                    EffectiveHedgeRatio: 0m,
                    TargetTotalShortWeight: crisisShort,
                    TargetBtcShortWeight: crisisShort * btcShare,
                    TargetEthShortWeight: crisisShort * (1m - btcShare),
                    BtcShare: btcShare,
                    EmergencyShortFunding: false);
            }

            return new PerpOverlayResult(
                Regime: HedgeRegime.CalmUnhedged,
                PortfolioBetaFraction: portBeta,
                EffectiveHedgeRatio: 0m,
                TargetTotalShortWeight: 0m,
                TargetBtcShortWeight: 0m,
                TargetEthShortWeight: 0m,
                BtcShare: btcShare,
                EmergencyShortFunding: emergencyShortFunding);
        }

        if (portBeta <= 0m)
        {
            return new PerpOverlayResult(
                Regime: HedgeRegime.CalmUnhedged,
                PortfolioBetaFraction: 0m,
                EffectiveHedgeRatio: 0m,
                TargetTotalShortWeight: 0m,
                TargetBtcShortWeight: 0m,
                TargetEthShortWeight: 0m,
                BtcShare: btcShare,
                EmergencyShortFunding: emergencyShortFunding);
        }

        // Regime 1: Bull Positive-Carry Overlay (only when real 8h funding exceeds CarryMinFunding8h).
        decimal carryRatio = 0m;
        if (fundingReady && rules.CarryHedgeMax > 0m && benchFunding >= rules.CarryMinFunding8h)
        {
            decimal fSpan = rules.CarryFullFunding8h - rules.CarryMinFunding8h;
            decimal fProg = fSpan > 0m ? Math.Clamp((benchFunding - rules.CarryMinFunding8h) / fSpan, 0m, 1m) : 1m;
            carryRatio = rules.CarryHedgeMin + (fProg * (rules.CarryHedgeMax - rules.CarryHedgeMin));
        }

        // Regime 2: Systemic Stress Beta-Neutralization (vol expansion OR correlation absorption spike).
        decimal stressRatio = (stress.IsValid && rules.StressHedgeMaxRatio > 0m)
            ? stress.StressScore * rules.StressHedgeMaxRatio
            : 0m;

        decimal effectiveRatio = Math.Max(carryRatio, stressRatio);
        HedgeRegime regime = HedgeRegime.CalmUnhedged;
        if (stressRatio > carryRatio && stressRatio >= 0.15m)
        {
            regime = HedgeRegime.SystemicStressShield;
        }
        else if (carryRatio > 0m)
        {
            regime = HedgeRegime.BullCarryOverlay;
        }
        else if (stressRatio > 0m)
        {
            regime = HedgeRegime.SystemicStressShield;
        }

        decimal targetShort = Math.Min(rules.MaxTotalPerpShortWeight, portBeta * effectiveRatio);
        return new PerpOverlayResult(
            Regime: regime,
            PortfolioBetaFraction: portBeta,
            EffectiveHedgeRatio: effectiveRatio,
            TargetTotalShortWeight: targetShort,
            TargetBtcShortWeight: targetShort * btcShare,
            TargetEthShortWeight: targetShort * (1m - btcShare),
            BtcShare: btcShare,
            EmergencyShortFunding: emergencyShortFunding);
    }

    public static (decimal CappedBtcNotional, decimal CappedEthNotional, bool MarginTrimNeeded) ApplyIsolatedPerpWalletShield(
        decimal desiredBtcNotional,
        decimal desiredEthNotional,
        decimal currentOpenPerpNotional,
        decimal perpWalletEquity,
        decimal maxNotionalToWalletRatio,
        decimal minEquityBuffer)
    {
        if (perpWalletEquity <= 0m || maxNotionalToWalletRatio <= 0m)
        {
            return (0m, 0m, currentOpenPerpNotional > 0m);
        }

        bool marginTrimNeeded = currentOpenPerpNotional > 0m
            && (perpWalletEquity / currentOpenPerpNotional) < minEquityBuffer;

        decimal maxAllowed = perpWalletEquity * (marginTrimNeeded ? maxNotionalToWalletRatio * 0.85m : maxNotionalToWalletRatio);
        decimal desiredTotal = Math.Max(0m, desiredBtcNotional) + Math.Max(0m, desiredEthNotional);

        if (desiredTotal <= maxAllowed || desiredTotal <= 0m)
        {
            return (Math.Max(0m, desiredBtcNotional), Math.Max(0m, desiredEthNotional), marginTrimNeeded);
        }

        decimal scale = maxAllowed / desiredTotal;
        return (Math.Max(0m, desiredBtcNotional) * scale, Math.Max(0m, desiredEthNotional) * scale, marginTrimNeeded);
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

    public static bool ShouldRebalanceWeight(decimal currentWeight, decimal targetWeight, decimal deadband)
    {
        if (currentWeight == 0m && targetWeight == 0m)
        {
            return false;
        }

        if (currentWeight == 0m || targetWeight == 0m)
        {
            return true;
        }

        return Math.Abs(targetWeight - currentWeight) >= deadband;
    }
}
