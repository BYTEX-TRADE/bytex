namespace Keyforse.HurstParkinsonRegime;

/// <summary>
/// Statistical persistence regime classified by the Lo-MacKinlay Variance Ratio.
/// </summary>
public enum MarketRegime
{
    /// <summary>Ambiguous / memoryless random-walk band (no-trade zone).</summary>
    RandomWalk = 0,

    /// <summary>Persistent / positively autocorrelated regime (H &gt; 0.5).</summary>
    Trending = 1,

    /// <summary>Anti-persistent / negatively autocorrelated regime (H &lt; 0.5).</summary>
    MeanReverting = 2,
}

/// <summary>
/// Deterministic streaming estimator computing Parkinson (1980) High-Low range volatility
/// and Lo-MacKinlay (1988) bias-corrected rolling Variance Ratio VR(q) with implied Hurst exponent.
/// </summary>
public sealed class HurstParkinsonEstimator
{
    private const double FourLn2 = 2.77258872223978123767; // 4 * ln(2)
    private const double VarFloor = 1e-16;

    private readonly int _window;
    private readonly int _lagQ;
    private readonly int _parkinsonPeriod;
    private readonly double _trendVrThreshold;
    private readonly double _revertVrThreshold;
    private readonly double _twoLnQ;

    // Ring buffer of closes (length window + 1 to form window 1-bar returns).
    private readonly double[] _closes;
    private int _closeIndex;
    private int _closeCount;
    private double _closeSum;

    // Ring buffer of single-bar Parkinson variances.
    private readonly double[] _parkinsonRing;
    private int _parkinsonIndex;
    private int _parkinsonCount;
    private double _parkinsonSum;

    /// <summary>
    /// Initializes a new <see cref="HurstParkinsonEstimator"/>.
    /// </summary>
    public HurstParkinsonEstimator(
        int varianceWindow,
        int varianceLagQ,
        int parkinsonPeriod,
        double trendVrThreshold,
        double revertVrThreshold)
    {
        if (varianceLagQ < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(varianceLagQ), "varianceLagQ must be >= 2.");
        }

        if (varianceWindow < varianceLagQ * 4)
        {
            throw new ArgumentOutOfRangeException(nameof(varianceWindow), "varianceWindow must be >= 4 * varianceLagQ.");
        }

        if (parkinsonPeriod < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(parkinsonPeriod), "parkinsonPeriod must be >= 2.");
        }

        if (!double.IsFinite(revertVrThreshold) || revertVrThreshold <= 0.0 || revertVrThreshold >= 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(revertVrThreshold), "revertVrThreshold must be in (0, 1).");
        }

        if (!double.IsFinite(trendVrThreshold) || trendVrThreshold <= 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(trendVrThreshold), "trendVrThreshold must be > 1.0.");
        }

        _window = varianceWindow;
        _lagQ = varianceLagQ;
        _parkinsonPeriod = parkinsonPeriod;
        _trendVrThreshold = trendVrThreshold;
        _revertVrThreshold = revertVrThreshold;
        _twoLnQ = 2.0 * Math.Log(varianceLagQ);

        _closes = new double[varianceWindow + 1];
        _parkinsonRing = new double[parkinsonPeriod];
    }

    /// <summary>True once both the Variance-Ratio window and Parkinson window are fully populated.</summary>
    public bool IsWarmedUp => _closeCount > _window && _parkinsonCount >= _parkinsonPeriod;

    /// <summary>Current Parkinson per-bar volatility (standard deviation of log-returns).</summary>
    public double ParkinsonSigma { get; private set; }

    /// <summary>Lo-MacKinlay bias-corrected Variance Ratio VR(q).</summary>
    public double VarianceRatio { get; private set; } = 1.0;

    /// <summary>Implied Hurst exponent H = 0.5 + ln(VR(q)) / (2 * ln(q)), clamped to [0.05, 0.95].</summary>
    public double ImpliedHurst { get; private set; } = 0.5;

    /// <summary>Current classified market regime.</summary>
    public MarketRegime Regime { get; private set; } = MarketRegime.RandomWalk;

    /// <summary>Rolling arithmetic mean of the most recent <c>varianceWindow + 1</c> closes.</summary>
    public double RollingMean { get; private set; }

    /// <summary>Most recent q-bar log-return ln(C_t / C_{t-q}).</summary>
    public double QBarLogReturn { get; private set; }

    /// <summary>Normalized stretch ln(C_t / RollingMean) / (ParkinsonSigma * sqrt(q)).</summary>
    public double MeanStretchZ { get; private set; }

    /// <summary>Most recent bar close location value (Close - Low) / (High - Low), or 0.5 on flat bars.</summary>
    public double CloseLocationValue { get; private set; } = 0.5;

    /// <summary>
    /// Computes the single-bar Parkinson (1980) variance estimate, clamped to be non-negative and finite.
    /// </summary>
    public static double ComputeBarParkinsonVariance(double high, double low)
    {
        if (!double.IsFinite(high) || !double.IsFinite(low) || high <= 0.0 || low <= 0.0 || high < low)
        {
            return 0.0;
        }

        double hl = Math.Log(high / low);
        double variance = (hl * hl) / FourLn2;
        return double.IsFinite(variance) && variance > 0.0 ? variance : 0.0;
    }

    /// <summary>
    /// Processes one OHLC bar. Returns false if the bar is non-finite or non-positive and therefore ignored.
    /// </summary>
    public bool Update(double open, double high, double low, double close)
    {
        if (!double.IsFinite(open) || !double.IsFinite(high) || !double.IsFinite(low) || !double.IsFinite(close))
        {
            return false;
        }

        if (open <= 0.0 || high <= 0.0 || low <= 0.0 || close <= 0.0 || high < low)
        {
            return false;
        }

        // 1. Update Parkinson variance ring buffer in O(1).
        double pVar = ComputeBarParkinsonVariance(high, low);
        if (_parkinsonCount >= _parkinsonPeriod)
        {
            _parkinsonSum -= _parkinsonRing[_parkinsonIndex];
        }

        _parkinsonRing[_parkinsonIndex] = pVar;
        _parkinsonSum = Math.Max(0.0, _parkinsonSum + pVar);
        _parkinsonIndex = (_parkinsonIndex + 1) % _parkinsonPeriod;
        _parkinsonCount++;

        // 2. Update close price ring buffer.
        int cap = _closes.Length;
        if (_closeCount >= cap)
        {
            _closeSum -= _closes[_closeIndex];
        }

        _closes[_closeIndex] = close;
        _closeSum += close;
        _closeIndex = (_closeIndex + 1) % cap;
        _closeCount++;

        double range = high - low;
        CloseLocationValue = range > 0.0 ? Math.Clamp((close - low) / range, 0.0, 1.0) : 0.5;

        if (!IsWarmedUp)
        {
            return true;
        }

        ParkinsonSigma = Math.Sqrt(_parkinsonSum / _parkinsonPeriod);
        RollingMean = _closeSum / cap;

        // 3. Compute Lo-MacKinlay (1988) bias-corrected Variance Ratio VR(q) over the last window 1-bar returns.
        // Oldest close is at _closeIndex, newest close is at (_closeIndex - 1 + cap) % cap.
        double oldestClose = _closes[_closeIndex];
        double newestClose = close;
        double muHat = Math.Log(newestClose / oldestClose) / _window;

        double sumSq1 = 0.0;
        for (int k = 0; k < _window; k++)
        {
            double cPrev = _closes[(_closeIndex + k) % cap];
            double cCurr = _closes[(_closeIndex + k + 1) % cap];
            double r1 = Math.Log(cCurr / cPrev) - muHat;
            sumSq1 += r1 * r1;
        }

        double var1 = sumSq1 / (_window - 1);

        int nq = _window - _lagQ + 1;
        double sumSqQ = 0.0;
        double qMu = _lagQ * muHat;
        for (int k = 0; k < nq; k++)
        {
            double cStart = _closes[(_closeIndex + k) % cap];
            double cEnd = _closes[(_closeIndex + k + _lagQ) % cap];
            double rq = Math.Log(cEnd / cStart) - qMu;
            sumSqQ += rq * rq;
        }

        // Lo-MacKinlay finite-sample bias correction denominator m = q * (W - q + 1) * (1 - q / W).
        double m = _lagQ * nq * (1.0 - ((double)_lagQ / _window));
        double varQ = m > 0.0 ? sumSqQ / m : 0.0;

        if (var1 > VarFloor && double.IsFinite(varQ) && varQ >= 0.0)
        {
            VarianceRatio = varQ / var1;
            double vrClamped = Math.Clamp(VarianceRatio, 1e-4, 100.0);
            ImpliedHurst = Math.Clamp(0.5 + (Math.Log(vrClamped) / _twoLnQ), 0.05, 0.95);
        }
        else
        {
            VarianceRatio = 1.0;
            ImpliedHurst = 0.5;
        }

        Regime = VarianceRatio >= _trendVrThreshold
            ? MarketRegime.Trending
            : VarianceRatio <= _revertVrThreshold
                ? MarketRegime.MeanReverting
                : MarketRegime.RandomWalk;

        // 4. Compute q-bar momentum and mean-reversion stretch.
        double cLagQ = _closes[(_closeIndex + _window - _lagQ) % cap];
        QBarLogReturn = cLagQ > 0.0 ? Math.Log(newestClose / cLagQ) : 0.0;

        double qSigma = ParkinsonSigma * Math.Sqrt(_lagQ);
        if (qSigma > 1e-8 && RollingMean > 0.0)
        {
            MeanStretchZ = Math.Log(newestClose / RollingMean) / qSigma;
        }
        else
        {
            MeanStretchZ = 0.0;
        }

        return true;
    }
}
