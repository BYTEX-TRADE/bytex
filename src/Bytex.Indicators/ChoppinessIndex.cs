using System.Numerics;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>Compares the sum of true ranges with the span of a rolling window.</summary>
/// <remarks>
/// A flat window returns zero. A gap from the close preceding the window can
/// take CHOP above 100. The first reading is available after <see cref="Period"/> inputs.
/// </remarks>
public sealed class ChoppinessIndex : Indicator
{
    public const int DefaultPeriod = 14;

    private const decimal TicksPerUnit = 1_000_000m;
    private readonly decimal _tickPriceLimit;
    private readonly decimal _logPeriod;
    private TickWindow? _ticks;
    private DecimalWindow? _decimals;

    public ChoppinessIndex(int period = DefaultPeriod)
        : base(FormattableString.Invariant($"CHOP({period})"))
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        Period = period;
        // Each range spans at most twice the chosen absolute tick bound.
        _tickPriceLimit = Math.Min(100_000_000m, (long.MaxValue / (2L * period)) / TicksPerUnit);
        _logPeriod = NaturalLog.Of(period);
    }

    public int Period { get; }

    public decimal Value { get; private set; }

    internal bool UsesDecimalFallback => _decimals is not null;

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    /// <summary>Treats the single price as a bar whose high, low and close are equal.</summary>
    public override void UpdateRaw(decimal value) => Update(value, value, value);

    /// <summary>Updates the indicator from a bar's high, low and close.</summary>
    public void Update(decimal high, decimal low, decimal close)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(high, low);

        if (_decimals is null && TryTick(high, out long tickHigh)
            && TryTick(low, out long tickLow) && TryTick(close, out long tickClose))
        {
            TickWindow window = _ticks ??= new TickWindow(Period);
            window.Add(tickHigh, tickLow, tickClose);
            if (window.Ready)
            {
                Value = Calculate(window.Total, window.Span);
                IsInitialized = true;
            }
        }
        else
        {
            if (_decimals is null)
            {
                _decimals = new DecimalWindow(Period);
                _ticks?.ReplayInto(_decimals);
                _ticks = null;
            }

            _decimals.Add(high, low, close);
            if (_decimals.Ready)
            {
                Value = _decimals.SpanIsZero ? 0m : _decimals.Calculate(this);
                IsInitialized = true;
            }
        }

        HasInputs = true;
    }

    public override void Reset()
    {
        base.Reset();
        _ticks = null;
        _decimals = null;
        Value = 0m;
    }

    private bool TryTick(decimal price, out long tick)
    {
        tick = 0;
        if (Math.Abs(price) > _tickPriceLimit)
        {
            return false;
        }

        decimal scaled = price * TicksPerUnit;
        if (scaled != decimal.Truncate(scaled))
        {
            return false;
        }

        tick = (long)scaled;
        return true;
    }

    private decimal Calculate(decimal total, decimal span, long totalDivisor = 1, long spanDivisor = 1)
    {
        if (span == 0m || total == 0m)
        {
            return 0m;
        }

        // Dividing the ordinary case first avoids cancellation between logarithms.
        if (totalDivisor == spanDivisor && (span >= 1m || total < span * decimal.MaxValue))
        {
            decimal ratio = total / span;
            if (ratio == 1m) { return 0m; }
            if (ratio == Period) { return 100m; }
            if (ratio != 0m) { return Finish(NaturalLog.Of(ratio)); }
        }

        decimal logRatio = NaturalLog.Of(total) - NaturalLog.Of(span)
            + NaturalLog.Of(totalDivisor) - NaturalLog.Of(spanDivisor);
        return Finish(logRatio);
    }

    private decimal Finish(decimal logRatio)
    {
        decimal reading = 100m * (logRatio / _logPeriod);
        // Suppress decimal round-off at the two conventional endpoints.
        if (Math.Abs(reading) <= 1e-24m) { return 0m; }
        return Math.Abs(reading - 100m) <= 1e-24m ? 100m : reading;
    }

    private sealed class TickWindow(int period)
    {
        private readonly TickBar[] _bars = new TickBar[period];
        private readonly ExtremeQueue<long> _highs = new(period, maximum: true);
        private readonly ExtremeQueue<long> _lows = new(period, maximum: false);
        private int _next;
        private int _count;
        private long _lastClose;
        private long? _closeBeforeWindow;

        private readonly record struct TickBar(long High, long Low, long Close, long Range);

        internal long Total { get; private set; }
        internal long Span { get; private set; }
        internal bool Ready => _count == _bars.Length;

        internal void Add(long high, long low, long close)
        {
            long range = _count == 0 ? high - low : Math.Max(high, _lastClose) - Math.Min(low, _lastClose);
            TickBar replaced = _bars[_next];
            Total = Total - replaced.Range + range;
            Span = _highs.Add(_next, high) - _lows.Add(_next, low);
            _bars[_next] = new TickBar(high, low, close, range);
            if (Ready) { _closeBeforeWindow = replaced.Close; }
            else { _count++; }
            if (++_next == _bars.Length) { _next = 0; }
            _lastClose = close;
        }

        internal void ReplayInto(DecimalWindow window)
        {
            if (_closeBeforeWindow is long previous)
            {
                window.SetPreviousClose(previous / TicksPerUnit);
            }

            int index = Ready ? _next : 0;
            for (int i = 0; i < _count; i++)
            {
                TickBar bar = _bars[index];
                window.Add(bar.High / TicksPerUnit, bar.Low / TicksPerUnit, bar.Close / TicksPerUnit);
                if (++index == _bars.Length) { index = 0; }
            }
        }
    }

    private sealed class DecimalWindow(int period)
    {
        private readonly (decimal Top, decimal Bottom)[] _ranges = new (decimal, decimal)[period];
        private readonly ExtremeQueue<decimal> _highs = new(period, maximum: true);
        private readonly ExtremeQueue<decimal> _lows = new(period, maximum: false);
        private WindowTotal _total;
        private decimal _previousClose;
        private bool _hasPreviousClose;
        private int _next;
        private int _count;
        private decimal _highest;
        private decimal _lowest;

        internal bool Ready => _count == _ranges.Length;
        internal bool SpanIsZero => _highest == _lowest;

        internal void SetPreviousClose(decimal close)
        {
            _hasPreviousClose = true;
            _previousClose = close;
        }

        internal void Add(decimal high, decimal low, decimal close)
        {
            decimal top = _hasPreviousClose ? Math.Max(high, _previousClose) : high;
            decimal bottom = _hasPreviousClose ? Math.Min(low, _previousClose) : low;
            (decimal oldTop, decimal oldBottom) = _ranges[_next];
            // Add the endpoints separately so spans wider than decimal stay exact.
            _total = _total.Replace(new WindowTotal(oldTop), top).Replace(new WindowTotal(-oldBottom), -bottom);
            _ranges[_next] = (top, bottom);
            _highest = _highs.Add(_next, high);
            _lowest = _lows.Add(_next, low);
            if (!Ready) { _count++; }
            if (++_next == _ranges.Length) { _next = 0; }
            SetPreviousClose(close);
        }

        internal decimal Calculate(ChoppinessIndex indicator)
        {
            decimal span;
            long spanDivisor = 1;
            try
            {
                span = _highest - _lowest;
            }
            catch (OverflowException)
            {
                spanDivisor = 2;
                span = new WindowTotal(_highest).Replace(new WindowTotal(_lowest), 0m).Divide(spanDivisor);
            }

            decimal total;
            long totalDivisor = 1;
            try
            {
                total = _total.Divide(totalDivisor);
            }
            catch (OverflowException)
            {
                totalDivisor = 2L * _ranges.Length;
                total = _total.Divide(totalDivisor);
            }

            _total = _total.Compact(total, totalDivisor);
            return indicator.Calculate(total, span, totalDivisor, spanDivisor);
        }
    }

    // The replaced ring slot is the oldest input. If it remains in this queue
    // it is at the head. Each input enters and leaves at most once.
    private sealed class ExtremeQueue<T>(int capacity, bool maximum) where T : struct, IComparisonOperators<T, T, bool>
    {
        private readonly (int Slot, T Value)[] _entries = new (int, T)[capacity];
        private int _head;
        private int _tail;
        private int _count;

        internal T Add(int slot, T value)
        {
            if (_count > 0 && _entries[_head].Slot == slot)
            {
                _head = Next(_head);
                _count--;
            }

            while (_count > 0)
            {
                int last = _tail == 0 ? _entries.Length - 1 : _tail - 1;
                T previous = _entries[last].Value;
                if (maximum ? previous > value : previous < value) { break; }
                _tail = last;
                _count--;
            }

            _entries[_tail] = (slot, value);
            _tail = Next(_tail);
            _count++;
            return _entries[_head].Value;
        }

        private int Next(int index) => index == _entries.Length - 1 ? 0 : index + 1;
    }

    private static class NaturalLog
    {
        private const int Bins = 32;
        private static readonly decimal LogTwo = OddSeries(1m / 3m, 36);
        private static readonly decimal[] Anchors = CreateAnchors();

        internal static decimal Of(decimal value)
        {
            int exponent = 0;
            while (value >= 2m) { value /= 2m; exponent++; }
            while (value < 1m) { value *= 2m; exponent--; }

            int bin = Math.Min((int)((value - 1m) * Bins), Bins - 1);
            decimal anchor = 1m + (decimal)bin / Bins;
            // The table reduces the residual to below 1/32. Eight odd terms
            // of 2*atanh((x-1)/(x+1)) suffice at decimal precision here.
            decimal residual = (value - anchor) / (value + anchor);
            return exponent * LogTwo + Anchors[bin] + OddSeries(residual, 8);
        }

        private static decimal[] CreateAnchors()
        {
            var values = new decimal[Bins];
            for (int i = 1; i < values.Length; i++)
            {
                values[i] = OddSeries((decimal)i / (2 * Bins + i), 36);
            }
            return values;
        }

        private static decimal OddSeries(decimal z, int terms)
        {
            decimal square = z * z;
            decimal term = z;
            decimal sum = z;
            for (int i = 1; i < terms; i++)
            {
                term *= square;
                sum += term / (2 * i + 1);
            }
            return 2m * sum;
        }
    }
}
