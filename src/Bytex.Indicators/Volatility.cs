using Bytex.Core.Model;
using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Average true range with Wilder's smoothing.
/// </summary>
public sealed class AverageTrueRange : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly int _period;
    private decimal _lastClose;
    private int _count;
    private WindowTotal _rangeTotal;

    public AverageTrueRange(int period = DefaultPeriod)
        : base($"ATR({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _period = period;
    }

    public int Period => _period;

    public decimal Value { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close) => Commit(Preview(high, low, close));

    internal readonly record struct Step(WindowTotal Total, decimal Value, decimal Close, bool Ready);

    internal Step Preview(decimal high, decimal low, decimal close)
    {
        decimal trueRange = high - low;
        if (HasInputs)
        {
            trueRange = Math.Max(trueRange, Math.Max(Math.Abs(high - _lastClose), Math.Abs(low - _lastClose)));
        }

        // Keep the unrounded numerator so repeated small changes can accumulate.
        WindowTotal total = _rangeTotal.Replace(new WindowTotal(IsInitialized ? Value : 0m), trueRange);
        int divisor = IsInitialized ? _period : _count + 1;
        decimal next = total.Divide(divisor);
        return new Step(total.Compact(next, divisor), next, close, divisor == _period);
    }

    internal void Commit(Step step)
    {
        _rangeTotal = step.Total;
        _lastClose = step.Close;
        Value = step.Value;
        HasInputs = true;
        if (_count < _period) { _count++; }
        IsInitialized = step.Ready;
    }

    public override void Reset()
    {
        base.Reset();
        _lastClose = 0m;
        _rangeTotal = default;
        _count = 0;
        Value = 0m;
    }
}

public sealed class BollingerBands : Indicator
{
    private readonly RollingWindow _window;
    private readonly decimal _k;

    /// <summary>The period and the band width this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 20;

    /// <summary>The period and the band width this indicator is conventionally used with.</summary>
    public const decimal DefaultBandWidth = 2m;

    public BollingerBands(int period = DefaultPeriod, decimal k = DefaultBandWidth, PriceType priceType = PriceType.Last)
        : base(FormattableString.Invariant($"BB({period},{k})"), priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(k, 0m);
        _window = new RollingWindow(period);
        _k = k;
    }

    public decimal Upper { get; private set; }

    public decimal Middle { get; private set; }

    public decimal Lower { get; private set; }

    public decimal Width => Middle == 0m ? 0m : (Upper - Lower) / Middle;

    public override void Update(Bar bar) => UpdateRaw(DecimalMath.Typical(bar));

    public override void UpdateRaw(decimal value)
    {
        var window = _window.Prepare(value);
        decimal middle = window.Average;
        decimal deviation = _window.StandardDeviation(window) * _k;
        decimal upper = middle + deviation;
        decimal lower = middle - deviation;
        window.Commit();
        HasInputs = true;
        Middle = middle;
        Upper = upper;
        Lower = lower;
        IsInitialized = _window.IsFull;
    }

    public override void Reset()
    {
        base.Reset();
        _window.Clear();
        Upper = Middle = Lower = 0m;
    }
}

public sealed class KeltnerChannel : Indicator
{
    private readonly ExponentialMovingAverage _ema;
    private readonly AverageTrueRange _atr;
    private readonly decimal _k;

    /// <summary>The periods and the band width this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 20;

    /// <summary>The periods and the band width this indicator is conventionally used with.</summary>
    public const decimal DefaultBandWidth = 2m;

    /// <summary>The periods and the band width this indicator is conventionally used with.</summary>
    public const int DefaultAtrPeriod = 10;

    public KeltnerChannel(int period = DefaultPeriod, decimal k = DefaultBandWidth, int atrPeriod = DefaultAtrPeriod)
        : base(FormattableString.Invariant($"KC({period},{k},{atrPeriod})"))
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(k, 0m);
        _ema = new ExponentialMovingAverage(period);
        _atr = new AverageTrueRange(atrPeriod);
        _k = k;
    }

    public decimal Upper { get; private set; }

    public decimal Middle { get; private set; }

    public decimal Lower { get; private set; }

    public override void Update(Bar bar) =>
        Compute(DecimalMath.Typical(bar), _atr.Preview(bar.High.Value, bar.Low.Value, bar.Close.Value));

    public override void UpdateRaw(decimal value) => Compute(value, _atr.Preview(value, value, value));

    private void Compute(decimal price, AverageTrueRange.Step range)
    {
        decimal middle = _ema.Preview(price);
        decimal width = _k * range.Value;
        decimal upper = middle + width;
        decimal lower = middle - width;
        _ema.Commit(middle);
        _atr.Commit(range);
        Middle = middle;
        Upper = upper;
        Lower = lower;
        HasInputs = true;
        IsInitialized = _ema.IsInitialized && _atr.IsInitialized;
    }

    public override void Reset()
    {
        base.Reset();
        _ema.Reset();
        _atr.Reset();
        Upper = Middle = Lower = 0m;
    }
}

public sealed class DonchianChannel : Indicator
{
    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;
    private readonly bool _excludeCurrent;

    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 20;

    /// <param name="period">How many bars the bands cover.</param>
    /// <param name="excludeCurrent">
    /// True computes the bands over the <paramref name="period"/> bars BEFORE the current one. With the current bar in
    /// the window its own high is the upper band, so "the close crossed above the upper band" can never be true and a
    /// breakout strategy written that way never trades. The default keeps the current bar in, as before.
    /// </param>
    public DonchianChannel(int period = DefaultPeriod, bool excludeCurrent = false)
        : base(excludeCurrent ? $"DC({period},excl)" : $"DC({period})")
    {
        _excludeCurrent = excludeCurrent;
        _highs = new RollingWindow(period);
        _lows = new RollingWindow(period);
    }

    public decimal Upper { get; private set; }

    public decimal Middle { get; private set; }

    public decimal Lower { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value);

    public override void Update(QuoteTick tick) => Update(tick.Ask.Value, tick.Bid.Value);

    public override void UpdateRaw(decimal value) => Update(value, value);

    public void Update(decimal high, decimal low)
    {
        var highs = _highs.Prepare(high);
        var lows = _lows.Prepare(low);
        bool ready = _excludeCurrent ? _highs.IsFull : highs.IsFull;
        if (!_excludeCurrent || _highs.Count > 0)
        {
            Upper = _excludeCurrent ? _highs.Max() : highs.Max();
            Lower = _excludeCurrent ? _lows.Min() : lows.Min();
            Middle = DecimalMath.Midpoint(Upper, Lower);
        }

        highs.Commit();
        lows.Commit();
        HasInputs = true;
        IsInitialized = ready;
    }

    public override void Reset()
    {
        base.Reset();
        _highs.Clear();
        _lows.Clear();
        Upper = Middle = Lower = 0m;
    }
}

/// <summary>
/// Average directional index with +DI and -DI.
/// </summary>
public sealed class AverageDirectionalIndex : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly int _period;
    private decimal _lastHigh;
    private decimal _lastLow;
    private decimal _lastClose;
    private decimal _smoothedTr;
    private decimal _smoothedPlusDm;
    private decimal _smoothedMinusDm;
    private decimal _adx;
    private decimal _dxSum;
    private int _dxCount;
    private int _count;

    public AverageDirectionalIndex(int period = DefaultPeriod)
        : base($"ADX({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _period = period;
    }

    public decimal Value => _adx;

    public decimal PlusDi { get; private set; }

    public decimal MinusDi { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        if (!HasInputs)
        {
            _lastHigh = high;
            _lastLow = low;
            _lastClose = close;
            HasInputs = true;
            return;
        }

        decimal upMove = high - _lastHigh;
        decimal downMove = _lastLow - low;
        decimal plusDm = upMove > downMove && upMove > 0m ? upMove : 0m;
        decimal minusDm = downMove > upMove && downMove > 0m ? downMove : 0m;
        decimal tr = Math.Max(high - low, Math.Max(Math.Abs(high - _lastClose), Math.Abs(low - _lastClose)));

        int count = _count + 1;
        decimal range = Smooth(_smoothedTr, tr);
        decimal positive = Smooth(_smoothedPlusDm, plusDm);
        decimal negative = Smooth(_smoothedMinusDm, minusDm);
        decimal Smooth(decimal previous, decimal increment) =>
            count <= _period ? previous + increment : previous - previous / _period + increment;

        // A flat bar leaves both ratios unchanged while Wilder weights decay.
        bool update = tr != 0m || _period == 1 || count <= _period;
        decimal plus = !update ? PlusDi : range == 0m ? 0m : positive / range * Scales.Percent;
        decimal minus = !update ? MinusDi : range == 0m ? 0m : negative / range * Scales.Percent;
        _lastHigh = high;
        _lastLow = low;
        _lastClose = close;
        _count = count;
        _smoothedTr = range;
        _smoothedPlusDm = positive;
        _smoothedMinusDm = negative;
        PlusDi = plus;
        MinusDi = minus;

        if (_count < _period)
        {
            // The directional movement sums are still filling, so the DI pair they give is not the real one yet and
            // the DX taken from it does not belong in the seed. Averaging those in never converged on Wilder's ADX.
            return;
        }

        decimal sum = PlusDi + MinusDi;
        decimal dx = sum == 0m ? 0m : Math.Abs(PlusDi - MinusDi) / sum * Scales.Percent;

        if (_dxCount < _period)
        {
            // Wilder seeds the ADX with the mean of the first N real DX values, which is why it appears on bar 2N-1.
            _dxSum += dx;
            _dxCount++;
            _adx = _dxSum / _dxCount;
        }
        else
        {
            _adx = (_adx * (_period - 1) + dx) / _period;
        }

        IsInitialized = _dxCount >= _period;
    }

    public override void Reset()
    {
        base.Reset();
        _lastHigh = _lastLow = _lastClose = 0m;
        _smoothedTr = _smoothedPlusDm = _smoothedMinusDm = 0m;
        _adx = _dxSum = 0m;
        _dxCount = 0;
        _count = 0;
        PlusDi = MinusDi = 0m;
    }
}

public sealed class AroonOscillator : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 25;

    private readonly RollingWindow _highs;
    private readonly RollingWindow _lows;
    private readonly int _period;

    public AroonOscillator(int period = DefaultPeriod)
        : base($"AROON({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _period = period;
        _highs = new RollingWindow(period + 1);
        _lows = new RollingWindow(period + 1);
    }

    public decimal AroonUp { get; private set; }

    public decimal AroonDown { get; private set; }

    public decimal Value => AroonUp - AroonDown;

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value);

    public override void UpdateRaw(decimal value) => Update(value, value);

    public void Update(decimal high, decimal low)
    {
        var highs = _highs.Prepare(high);
        var lows = _lows.Prepare(low);
        highs.Commit();
        lows.Commit();
        HasInputs = true;

        int periodsSinceHigh = 0;
        int periodsSinceLow = 0;
        decimal maxHigh = decimal.MinValue;
        decimal minLow = decimal.MaxValue;
        for (int i = 0; i < _highs.Count; i++)
        {
            if (_highs[i] >= maxHigh)
            {
                maxHigh = _highs[i];
                periodsSinceHigh = _highs.Count - 1 - i;
            }

            if (_lows[i] <= minLow)
            {
                minLow = _lows[i];
                periodsSinceLow = _lows.Count - 1 - i;
            }
        }

        AroonUp = (_period - periodsSinceHigh) / (decimal)_period * Scales.Percent;
        AroonDown = (_period - periodsSinceLow) / (decimal)_period * Scales.Percent;
        IsInitialized = _highs.IsFull;
    }

    public override void Reset()
    {
        base.Reset();
        _highs.Clear();
        _lows.Clear();
        AroonUp = AroonDown = 0m;
    }
}

/// <summary>
/// Yang-Zhang OHLC historical volatility estimator: combines overnight jump variance, open-to-close variance,
/// and drift-independent Rogers-Satchell intraday range variance into a minimum-variance per-bar volatility
/// estimate (Yang &amp; Zhang, 2000).
/// </summary>
public sealed class YangZhangVolatility : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly int _period;
    private readonly double _k;
    private readonly double[] _overnight;
    private readonly double[] _openClose;
    private readonly double[] _rogersSatchell;
    private int _head;
    private int _count;
    private decimal _previousClose;
    private bool _hasPreviousClose;

    public YangZhangVolatility(int period = DefaultPeriod)
        : base($"YZV({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        _period = period;
        _k = 0.34 / (1.34 + ((double)(period + 1) / (period - 1)));
        _overnight = new double[period];
        _openClose = new double[period];
        _rogersSatchell = new double[period];
    }

    public int Period => _period;

    /// <summary>Combined Yang-Zhang per-bar log-return volatility (non-negative).</summary>
    public decimal Value { get; private set; }

    /// <summary>Sample standard deviation of overnight close-to-open log returns.</summary>
    public decimal OvernightVolatility { get; private set; }

    /// <summary>Sample standard deviation of intraday open-to-close log returns.</summary>
    public decimal OpenCloseVolatility { get; private set; }

    /// <summary>Root mean Rogers-Satchell intraday range variance.</summary>
    public decimal RogersSatchellVolatility { get; private set; }

    public override void Update(Bar bar) => Update(bar.Open.Value, bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) =>
        throw new NotSupportedException("Yang-Zhang volatility requires open, high, low and close bar prices.");

    public override void Update(QuoteTick tick) => throw new NotSupportedException("Yang-Zhang volatility needs bars.");

    public override void Update(TradeTick tick) => throw new NotSupportedException("Yang-Zhang volatility needs bars.");

    public void Update(decimal open, decimal high, decimal low, decimal close)
    {
        HasInputs = true;

        if (!_hasPreviousClose)
        {
            _previousClose = close;
            _hasPreviousClose = true;
            return;
        }

        double o = 0.0;
        double c = 0.0;
        double rs = 0.0;
        if (open > 0m && high > 0m && low > 0m && close > 0m && _previousClose > 0m)
        {
            double dOpen = (double)open;
            double dHigh = (double)high;
            double dLow = (double)low;
            double dClose = (double)close;
            double dPrev = (double)_previousClose;

            o = Math.Log(dOpen / dPrev);
            c = Math.Log(dClose / dOpen);
            double u = Math.Log(dHigh / dOpen);
            double d = Math.Log(dLow / dOpen);
            rs = (u * (u - c)) + (d * (d - c));
        }

        _previousClose = close;

        _overnight[_head] = o;
        _openClose[_head] = c;
        _rogersSatchell[_head] = rs;
        _head = (_head + 1) % _period;
        if (_count < _period)
        {
            _count++;
        }

        if (_count < _period)
        {
            return;
        }

        double meanO = 0.0;
        double meanC = 0.0;
        double sumRs = 0.0;
        for (int i = 0; i < _period; i++)
        {
            meanO += _overnight[i];
            meanC += _openClose[i];
            sumRs += _rogersSatchell[i];
        }

        meanO /= _period;
        meanC /= _period;

        double sumSqO = 0.0;
        double sumSqC = 0.0;
        for (int i = 0; i < _period; i++)
        {
            double diffO = _overnight[i] - meanO;
            double diffC = _openClose[i] - meanC;
            sumSqO += diffO * diffO;
            sumSqC += diffC * diffC;
        }

        double varO = sumSqO / (_period - 1);
        double varC = sumSqC / (_period - 1);
        double varRs = Math.Max(0.0, sumRs / _period);
        double varYz = Math.Max(0.0, varO + (_k * varC) + ((1.0 - _k) * varRs));

        OvernightVolatility = SafeSqrtDecimal(varO);
        OpenCloseVolatility = SafeSqrtDecimal(varC);
        RogersSatchellVolatility = SafeSqrtDecimal(varRs);
        Value = SafeSqrtDecimal(varYz);
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        Array.Clear(_overnight);
        Array.Clear(_openClose);
        Array.Clear(_rogersSatchell);
        _head = 0;
        _count = 0;
        _previousClose = 0m;
        _hasPreviousClose = false;
        Value = 0m;
        OvernightVolatility = 0m;
        OpenCloseVolatility = 0m;
        RogersSatchellVolatility = 0m;
    }

    private static decimal SafeSqrtDecimal(double variance)
    {
        if (!double.IsFinite(variance) || variance <= 0.0)
        {
            return 0m;
        }

        double sd = Math.Sqrt(variance);
        return double.IsFinite(sd) && sd <= (double)decimal.MaxValue ? (decimal)sd : 0m;
    }
}
