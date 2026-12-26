using Bytex.Core.Model.Data;
using Bytex.Indicators;

namespace Bytex.Community.VolatilityRegimeBreakout;

/// <summary>
/// Pure-decimal implementation of the Yang-Zhang (2000) drift-independent OHLC volatility estimator.
///
/// <para>
/// Combines overnight (inter-bar close-to-open) variance, open-to-close return variance, and the
/// Rogers-Satchell intraday range variance with the minimum-variance optimal weighting factor
/// <c>k = 0.34 / (1.34 + (N + 1) / (N - 1))</c>. Also exposes <see cref="JumpShare"/> =
/// <c>OvernightVariance / Variance</c> so strategies can distinguish orderly intraday expansion
/// from inter-bar gap shocks.
/// </para>
/// </summary>
public sealed class YangZhangVolatilityEstimator : Indicator
{
    public const int DefaultPeriod = 14;

    private const decimal Alpha = 1.34m;
    private const decimal Ln2 = 0.6931471805599453094172321215m;
    private const decimal Ln10 = 2.3025850929940456840179914547m;
    private const decimal Sqrt2 = 1.4142135623730950488016887242m;
    private const decimal InvSqrt2 = 0.7071067811865475244008443621m;

    private readonly int _period;
    private readonly decimal _k;
    private readonly RollingWindow _overnightReturns;
    private readonly RollingWindow _openCloseReturns;
    private readonly RollingWindow _rogersSatchellTerms;
    private decimal _prevClose;

    public YangZhangVolatilityEstimator(int period = DefaultPeriod)
        : base(FormattableString.Invariant($"YZVOL({period})"))
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        _period = period;
        _k = (Alpha - 1m) / (Alpha + (period + 1m) / (period - 1m));
        _overnightReturns = new RollingWindow(period);
        _openCloseReturns = new RollingWindow(period);
        _rogersSatchellTerms = new RollingWindow(period);
    }

    public int Period => _period;

    /// <summary>Yang-Zhang optimal weight <c>k</c> on the open-to-close variance component.</summary>
    public decimal OptimalK => _k;

    /// <summary>Per-bar Yang-Zhang volatility (standard deviation of log-returns).</summary>
    public decimal Value { get; private set; }

    /// <summary>Total Yang-Zhang variance <c>sigma_o^2 + k * sigma_c^2 + (1 - k) * sigma_rs^2</c>.</summary>
    public decimal Variance { get; private set; }

    /// <summary>Sample variance of inter-bar close-to-open log returns.</summary>
    public decimal OvernightVariance { get; private set; }

    /// <summary>Sample variance of open-to-close log returns.</summary>
    public decimal OpenCloseVariance { get; private set; }

    /// <summary>Mean Rogers-Satchell intraday range variance.</summary>
    public decimal RogersSatchellVariance { get; private set; }

    /// <summary>
    /// Fraction of total variance attributable to inter-bar overnight/gap jumps, in <c>[0, 1]</c>.
    /// Zero when total variance is zero.
    /// </summary>
    public decimal JumpShare { get; private set; }

    public override void Update(Bar bar) =>
        Update(bar.Open.Value, bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("Yang-Zhang volatility requires OHLC bars, not a single scalar price.");

    public override void Update(QuoteTick tick) =>
        throw new NotSupportedException("Yang-Zhang volatility requires OHLC bars.");

    public override void Update(TradeTick tick) =>
        throw new NotSupportedException("Yang-Zhang volatility requires OHLC bars.");

    public void Update(decimal open, decimal high, decimal low, decimal close)
    {
        if (open <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(open), "OHLC prices must be strictly positive.");
        }

        if (high <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(high), "OHLC prices must be strictly positive.");
        }

        if (low <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(low), "OHLC prices must be strictly positive.");
        }

        if (close <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(close), "OHLC prices must be strictly positive.");
        }

        if (high < low || high < open || high < close || low > open || low > close)
        {
            throw new ArgumentOutOfRangeException(nameof(high), "Bar must satisfy low <= open, close <= high.");
        }

        if (!HasInputs)
        {
            _prevClose = close;
            HasInputs = true;
            return;
        }

        decimal o = DecimalLn(open / _prevClose);
        decimal c = DecimalLn(close / open);
        decimal u = DecimalLn(high / open);
        decimal d = DecimalLn(low / open);
        decimal rs = u * (u - c) + d * (d - c);
        if (rs < 0m)
        {
            rs = 0m;
        }

        _prevClose = close;
        _overnightReturns.Add(o);
        _openCloseReturns.Add(c);
        _rogersSatchellTerms.Add(rs);

        if (!_overnightReturns.IsFull)
        {
            return;
        }

        OvernightVariance = SampleVariance(_overnightReturns);
        OpenCloseVariance = SampleVariance(_openCloseReturns);
        RogersSatchellVariance = Math.Max(0m, _rogersSatchellTerms.Average);
        Variance = Math.Max(0m, OvernightVariance + _k * OpenCloseVariance + (1m - _k) * RogersSatchellVariance);
        Value = Variance == 0m ? 0m : DecimalMath.Sqrt(Variance);
        JumpShare = Variance == 0m ? 0m : Math.Clamp(OvernightVariance / Variance, 0m, 1m);
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _overnightReturns.Clear();
        _openCloseReturns.Clear();
        _rogersSatchellTerms.Clear();
        _prevClose = 0m;
        Value = 0m;
        Variance = 0m;
        OvernightVariance = 0m;
        OpenCloseVariance = 0m;
        RogersSatchellVariance = 0m;
        JumpShare = 0m;
    }

    private static decimal SampleVariance(RollingWindow window)
    {
        int n = window.Count;
        decimal mean = window.Average;
        decimal sumSq = 0m;
        for (int i = 0; i < n; i++)
        {
            decimal diff = window[i] - mean;
            sumSq += diff * diff;
        }

        return sumSq / (n - 1);
    }

    /// <summary>
    /// Pure-decimal natural logarithm so this community strategy stays independent of unreleased engine helpers
    /// and never introduces IEEE-754 double arithmetic.
    /// </summary>
    internal static decimal DecimalLn(decimal value)
    {
        if (value <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Logarithm requires a strictly positive value.");
        }

        if (value == 1m)
        {
            return 0m;
        }

        int pow10 = 0;
        while (value >= 10m)
        {
            value /= 10m;
            pow10++;
        }

        while (value < 0.1m)
        {
            value *= 10m;
            pow10--;
        }

        int pow2 = 0;
        while (value > Sqrt2)
        {
            value /= 2m;
            pow2++;
        }

        while (value < InvSqrt2)
        {
            value *= 2m;
            pow2--;
        }

        decimal t = (value - 1m) / (value + 1m);
        decimal t2 = t * t;
        decimal term = t;
        decimal sum = t;
        for (int k = 3; k <= 59; k += 2)
        {
            term *= t2;
            decimal delta = term / k;
            if (delta == 0m)
            {
                break;
            }

            sum += delta;
        }

        return 2m * sum + pow10 * Ln10 + pow2 * Ln2;
    }
}
