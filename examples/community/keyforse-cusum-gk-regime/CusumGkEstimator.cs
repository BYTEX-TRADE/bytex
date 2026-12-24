namespace Keyforse.CusumGkRegime;

/// <summary>
/// Deterministic streaming estimator combining the Garman-Klass (1980) OHLC variance
/// estimator with Page's two-sided sequential CUSUM structural-break detector.
/// </summary>
public sealed class CusumGkEstimator
{
    private const double TwoLn2Minus1 = 0.38629436111989061883; // 2*ln(2) - 1
    private const double SigmaFloor = 1e-8;
    private const double MaxAbsZ = 10.0;

    private readonly int _shortPeriod;
    private readonly int _longPeriod;
    private readonly double _driftK;
    private readonly double _compressionThreshold;
    private readonly int _compressionLookback;

    private readonly double[] _gkRing;
    private int _gkIndex;
    private int _barCount;
    private double _shortSum;
    private double _longSum;

    private double _prevClose;
    private bool _hasPrevClose;
    private int _barsSinceCompression = int.MaxValue;

    /// <summary>
    /// Initializes a new <see cref="CusumGkEstimator"/>.
    /// </summary>
    public CusumGkEstimator(
        int shortPeriod,
        int longPeriod,
        double driftK,
        double compressionThreshold,
        int compressionLookback)
    {
        if (shortPeriod < 2)
        {
            throw new ArgumentOutOfRangeException(nameof(shortPeriod), "shortPeriod must be >= 2.");
        }

        if (longPeriod <= shortPeriod)
        {
            throw new ArgumentOutOfRangeException(nameof(longPeriod), "longPeriod must be > shortPeriod.");
        }

        if (!double.IsFinite(driftK) || driftK < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(driftK), "driftK must be finite and >= 0.");
        }

        if (!double.IsFinite(compressionThreshold) || compressionThreshold <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(compressionThreshold), "compressionThreshold must be finite and > 0.");
        }

        if (compressionLookback < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(compressionLookback), "compressionLookback must be >= 0.");
        }

        _shortPeriod = shortPeriod;
        _longPeriod = longPeriod;
        _driftK = driftK;
        _compressionThreshold = compressionThreshold;
        _compressionLookback = compressionLookback;
        _gkRing = new double[longPeriod];
    }

    /// <summary>True once at least <c>longPeriod</c> valid bars have been processed.</summary>
    public bool IsWarmedUp => _barCount >= _longPeriod;

    /// <summary>Short-window Garman-Klass per-bar log-return volatility (standard deviation).</summary>
    public double ShortSigma { get; private set; }

    /// <summary>Long-window Garman-Klass per-bar log-return volatility (standard deviation).</summary>
    public double LongSigma { get; private set; }

    /// <summary>Ratio of short-window to long-window Garman-Klass volatility.</summary>
    public double VolatilityRatio { get; private set; } = 1.0;

    /// <summary>Upward Page CUSUM accumulator.</summary>
    public double CusumPositive { get; private set; }

    /// <summary>Downward Page CUSUM accumulator.</summary>
    public double CusumNegative { get; private set; }

    /// <summary>Most recent standardized log-return z-score.</summary>
    public double LastStandardizedReturn { get; private set; }

    /// <summary>Most recent bar close location value (Close - Low) / (High - Low), or 0.5 on flat bars.</summary>
    public double CloseLocationValue { get; private set; } = 0.5;

    /// <summary>True when compression gating is disabled or a compressed bar occurred within lookback.</summary>
    public bool WasRecentlyCompressed => _compressionLookback == 0 || _barsSinceCompression <= _compressionLookback;

    /// <summary>
    /// Computes the single-bar Garman-Klass variance estimate, clamped to be non-negative and finite.
    /// </summary>
    public static double ComputeBarGkVariance(double open, double high, double low, double close)
    {
        if (!double.IsFinite(open) || !double.IsFinite(high) || !double.IsFinite(low) || !double.IsFinite(close))
        {
            return 0.0;
        }

        if (open <= 0.0 || high <= 0.0 || low <= 0.0 || close <= 0.0 || high < low)
        {
            return 0.0;
        }

        double hl = Math.Log(high / low);
        double co = Math.Log(close / open);
        double variance = (0.5 * hl * hl) - (TwoLn2Minus1 * co * co);
        return double.IsFinite(variance) && variance > 0.0 ? variance : 0.0;
    }

    /// <summary>
    /// Resets both CUSUM accumulators to zero (for example, immediately after a trade entry or exit).
    /// </summary>
    public void ResetCusum()
    {
        CusumPositive = 0.0;
        CusumNegative = 0.0;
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

        double gkVar = ComputeBarGkVariance(open, high, low, close);

        // Maintain exact O(1) rolling sums for both long and short windows.
        if (_barCount >= _longPeriod)
        {
            _longSum -= _gkRing[_gkIndex];
        }

        if (_barCount >= _shortPeriod)
        {
            int shortOutIdx = (_gkIndex - _shortPeriod + _longPeriod) % _longPeriod;
            _shortSum -= _gkRing[shortOutIdx];
        }

        _gkRing[_gkIndex] = gkVar;
        _longSum += gkVar;
        _shortSum += gkVar;
        _gkIndex = (_gkIndex + 1) % _longPeriod;
        _barCount++;

        // Guard against floating-point drift below zero.
        if (_longSum < 0.0)
        {
            _longSum = 0.0;
        }

        if (_shortSum < 0.0)
        {
            _shortSum = 0.0;
        }

        double range = high - low;
        CloseLocationValue = range > 0.0 ? Math.Clamp((close - low) / range, 0.0, 1.0) : 0.5;

        if (_barCount >= _longPeriod)
        {
            double shortVar = _shortSum / _shortPeriod;
            double longVar = _longSum / _longPeriod;
            ShortSigma = Math.Sqrt(Math.Max(shortVar, 0.0));
            LongSigma = Math.Sqrt(Math.Max(longVar, 0.0));
            VolatilityRatio = LongSigma > SigmaFloor ? ShortSigma / LongSigma : 1.0;

            if (VolatilityRatio <= _compressionThreshold)
            {
                _barsSinceCompression = 0;
            }
            else if (_barsSinceCompression < int.MaxValue)
            {
                _barsSinceCompression++;
            }

            if (_hasPrevClose && _prevClose > 0.0)
            {
                double logRet = Math.Log(close / _prevClose);
                double denom = Math.Max(LongSigma, SigmaFloor);
                double z = Math.Clamp(logRet / denom, -MaxAbsZ, MaxAbsZ);
                LastStandardizedReturn = z;
                CusumPositive = Math.Max(0.0, CusumPositive + z - _driftK);
                CusumNegative = Math.Max(0.0, CusumNegative - z - _driftK);
            }
        }

        _prevClose = close;
        _hasPrevClose = true;
        return true;
    }
}
