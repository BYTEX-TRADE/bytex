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

    public void Update(decimal high, decimal low, decimal close)
    {
        decimal trueRange = high - low;
        if (HasInputs)
        {
            trueRange = Math.Max(trueRange, Math.Max(Math.Abs(high - _lastClose), Math.Abs(low - _lastClose)));
        }

        _lastClose = close;
        HasInputs = true;
        _count++;
        Value += (trueRange - Value) / Math.Min(_count, _period);

        IsInitialized = _count >= _period;
    }

    public override void Reset()
    {
        base.Reset();
        _lastClose = 0m;
        _count = 0;
        Value = 0m;
    }
}

/// <summary>
/// Choppiness Index (CHOP). Compares the sum of true ranges with the high-low span
/// of the last <see cref="Period"/> bars.
/// </summary>
/// <remarks>
/// CHOP = 100 × log10(sum(TR) / (highestHigh − lowestLow)) / log10(period).
/// The first true range is high minus low. Each later one spans the bar and the
/// preceding close, even when that close leaves the window. A gap into the window
/// can take CHOP above 100. Ratios at or below one give zero and readings within
/// 1e-24 points of 100 round to 100.
/// </remarks>
public sealed class ChoppinessIndex : Indicator
{
    /// <summary>The period this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 14;

    private readonly (decimal High, decimal Low)[] _trueRanges;
    private readonly RollingExtreme _highs;
    private readonly RollingExtreme _lows;
    private readonly decimal _logPeriod;
    private WindowTotal _total;
    private decimal _lastClose;
    private int _slot;

    /// <summary>Creates a Choppiness Index for a rolling window of bars.</summary>
    /// <param name="period">Number of bars in the window, including the current bar.</param>
    /// <exception cref="ArgumentOutOfRangeException">The period is less than two.</exception>
    public ChoppinessIndex(int period = DefaultPeriod)
        : base(FormattableString.Invariant($"CHOP({period})"))
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        _trueRanges = new (decimal, decimal)[period];
        _highs = new RollingExtreme(period, maximum: true);
        _lows = new RollingExtreme(period, maximum: false);
        _logPeriod = LogRatio(period, 1m);
    }

    /// <summary>Number of inputs needed for the first reading.</summary>
    public int Period => _trueRanges.Length;

    /// <summary>
    /// Lower values indicate a trend and higher values indicate more backtracking.
    /// Zero during warm-up or when the span or sum of true ranges is zero.
    /// A full flat window remains initialized.
    /// </summary>
    public decimal Value { get; private set; }

    /// <summary>Uses the bar's high, low and close.</summary>
    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    /// <summary>Treats a single price as a bar with identical high, low and close.</summary>
    public override void UpdateRaw(decimal value) => Update(value, value, value);

    /// <summary>Adds a bar and updates CHOP once the window is full.</summary>
    public void Update(decimal high, decimal low, decimal close)
    {
        // TR is the span of the bar and the previous close. Keep both endpoints
        // so even a difference wider than decimal goes into the exact accumulator.
        decimal top = HasInputs ? Math.Max(high, _lastClose) : high;
        decimal bottom = HasInputs ? Math.Min(low, _lastClose) : low;
        (decimal oldTop, decimal oldBottom) = _trueRanges[_slot];
        _total = _total.Replace(new WindowTotal(oldTop), top)
            .Replace(new WindowTotal(-oldBottom), -bottom);
        _trueRanges[_slot] = (top, bottom);
        decimal highest = _highs.Add(_slot, high);
        decimal lowest = _lows.Add(_slot, low);
        _slot = (_slot + 1) % Period;
        _lastClose = close;
        HasInputs = true;
        IsInitialized = IsInitialized || _slot == 0;
        if (IsInitialized)
        {
            Value = Calculate(highest, lowest);
        }
    }

    private decimal Calculate(decimal highest, decimal lowest)
    {
        const decimal EndpointTolerance = 1e-24m;

        // A zero span can coexist with a nonzero true range after a gap.
        if (highest <= lowest)
        {
            return 0m;
        }

        WindowTotal range = new WindowTotal(highest).Replace(new WindowTotal(lowest), 0m);
        decimal span = range.ScaledValue(out int spanPower);
        decimal total = _total.ScaledValue(out int totalPower);
        _total = _total.Compact(total, 1L << totalPower);

        // A ratio of one (or just below it from rounding) is a straight move.
        if (total <= 0m || (totalPower == spanPower && total <= span))
        {
            return 0m;
        }

        decimal logRatio = LogRatio(total, span, totalPower - spanPower);
        decimal chop = Scales.Percent * logRatio / _logPeriod;
        // Absorb decimal roundoff at 100, preserving genuine gaps into the window.
        return Math.Abs(chop - Scales.Percent) <= EndpointTolerance ? Scales.Percent : Math.Max(0m, chop);
    }

    /// <summary>Clears the window and forgets the previous close.</summary>
    public override void Reset()
    {
        base.Reset();
        Array.Clear(_trueRanges);
        _highs.Clear();
        _lows.Clear();
        _total = default;
        _slot = 0;
        _lastClose = 0m;
        Value = 0m;
    }

    // The base cancels in CHOP. Compute ln(2^exponent × numerator / denominator).
    // Reduce to [1, 2) before dividing so even a large gap over a tiny span fits.
    private static decimal LogRatio(decimal numerator, decimal denominator, int exponent = 0)
    {
        const decimal LogTwo = 0.6931471805599453094172321215m;
        if (numerator < denominator)
        {
            return -LogRatio(denominator, numerator, -exponent);
        }

        while (numerator - denominator >= denominator)
        {
            denominator *= 2m;
            exponent++;
        }

        // ln(x) = 2(z + z^3/3 + z^5/5 + ...), z = (x - 1)/(x + 1).
        // Here z <= 1/3, so each power shrinks by at least a factor of nine.
        // Start with 2z to retain a one-unit overlap at the finest decimal scale.
        decimal ratio = numerator / denominator;
        decimal term = 2m * (ratio - 1m) / (ratio + 1m);
        decimal square = term * term / 4m;
        decimal sum = term;
        for (int divisor = 3; term != 0m; divisor += 2)
        {
            term *= square;
            sum += term / divisor;
        }

        return exponent * LogTwo + sum;
    }

    // A monotone queue of candidates, oldest first. Each bar enters and leaves
    // at most once. Reusing its slot expires it without an ever-growing bar counter.
    private sealed class RollingExtreme
    {
        private readonly (int Slot, decimal Value)[] _buffer;
        private readonly bool _maximum;
        private int _head;
        private int _count;

        internal RollingExtreme(int period, bool maximum)
        {
            _buffer = new (int, decimal)[period];
            _maximum = maximum;
        }

        internal decimal Add(int slot, decimal value)
        {
            if (_count > 0 && _buffer[_head].Slot == slot)
            {
                _head = (_head + 1) % _buffer.Length;
                _count--;
            }

            while (_count > 0)
            {
                decimal last = _buffer[(_head + _count - 1) % _buffer.Length].Value;
                if (_maximum ? last > value : last < value)
                {
                    break;
                }

                _count--;
            }

            _buffer[(_head + _count) % _buffer.Length] = (slot, value);
            _count++;
            return _buffer[_head].Value;
        }

        internal void Clear() => _head = _count = 0;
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

    public override void Update(Bar bar) => UpdateRaw((bar.High.Value + bar.Low.Value + bar.Close.Value) / 3m);

    public override void UpdateRaw(decimal value)
    {
        _window.Add(value);
        HasInputs = true;
        Middle = _window.Average;
        decimal deviation = _window.StandardDeviation() * _k;
        Upper = Middle + deviation;
        Lower = Middle - deviation;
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

    public override void Update(Bar bar)
    {
        decimal typical = (bar.High.Value + bar.Low.Value + bar.Close.Value) / 3m;
        _ema.UpdateRaw(typical);
        _atr.Update(bar.High.Value, bar.Low.Value, bar.Close.Value);
        Compute();
    }

    public override void UpdateRaw(decimal value)
    {
        _ema.UpdateRaw(value);
        _atr.Update(value, value, value);
        Compute();
    }

    private void Compute()
    {
        Middle = _ema.Value;
        Upper = Middle + _k * _atr.Value;
        Lower = Middle - _k * _atr.Value;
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
        if (_excludeCurrent)
        {
            // Read the bands from the bars already in the window, then let this bar in: the values a caller sees
            // describe the period before the bar it just passed, which is what a breakout is measured against.
            bool ready = _highs.IsFull;
            if (_highs.Count > 0)
            {
                Upper = _highs.Max();
                Lower = _lows.Min();
                Middle = (Upper + Lower) / 2m;
            }

            _highs.Add(high);
            _lows.Add(low);
            HasInputs = true;
            IsInitialized = ready;
            return;
        }

        _highs.Add(high);
        _lows.Add(low);
        Upper = _highs.Max();
        Lower = _lows.Min();
        Middle = (Upper + Lower) / 2m;
        HasInputs = true;
        IsInitialized = _highs.IsFull;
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

        _lastHigh = high;
        _lastLow = low;
        _lastClose = close;
        _count++;

        if (_count <= _period)
        {
            _smoothedTr += tr;
            _smoothedPlusDm += plusDm;
            _smoothedMinusDm += minusDm;
        }
        else
        {
            _smoothedTr = _smoothedTr - _smoothedTr / _period + tr;
            _smoothedPlusDm = _smoothedPlusDm - _smoothedPlusDm / _period + plusDm;
            _smoothedMinusDm = _smoothedMinusDm - _smoothedMinusDm / _period + minusDm;
        }

        // A flat bar leaves both ratios unchanged while Wilder weights decay. The period-one
        // case forgets the preceding bar entirely. Zero range contributes a zero DX to the seed.
        if (tr != 0m || _period == 1 || _count <= _period)
        {
            PlusDi = _smoothedTr == 0m ? 0m : _smoothedPlusDm / _smoothedTr * Scales.Percent;
            MinusDi = _smoothedTr == 0m ? 0m : _smoothedMinusDm / _smoothedTr * Scales.Percent;
        }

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
        _highs.Add(high);
        _lows.Add(low);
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
