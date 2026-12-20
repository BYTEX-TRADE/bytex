// Range Compression Ratio — custom indicator in Bytex.Indicators format.
// Derive from Indicator and override Update(Bar) for full OHLC, per
// docs/concepts/indicators.md ("Writing your own"). Entrant jin0502.
using System;
using System.Collections.Generic;

namespace Community.Indicators;

public sealed class RangeCompressionRatio : Indicator
{
    private readonly int _period;
    private readonly Queue<(decimal High, decimal Low, decimal TrueRange)> _window = new();
    private decimal _prevClose;
    private bool _hasPrev;

    public RangeCompressionRatio(int period)
    {
        if (period < 2) throw new ArgumentOutOfRangeException(nameof(period));
        _period = period;
    }

    public decimal Value { get; private set; }

    public override void Update(Bar bar)
    {
        decimal tr = _hasPrev
            ? Math.Max(bar.High - bar.Low,
                Math.Max(Math.Abs(bar.High - _prevClose), Math.Abs(bar.Low - _prevClose)))
            : bar.High - bar.Low;
        _prevClose = bar.Close; _hasPrev = true;
        _window.Enqueue((bar.High, bar.Low, tr));
        if (_window.Count > _period) _window.Dequeue();
        if (_window.Count < _period) { IsInitialized = false; return; }
        decimal hi = decimal.MinValue, lo = decimal.MaxValue, trSum = 0m;
        foreach (var w in _window)
        {
            hi = Math.Max(hi, w.High); lo = Math.Min(lo, w.Low); trSum += w.TrueRange;
        }
        decimal meanTr = trSum / _period;
        Value = meanTr == 0m ? 0m : (hi - lo) / (_period * meanTr);
        IsInitialized = true;
    }

    public override void Reset()
    {
        _window.Clear(); _hasPrev = false; Value = 0m; IsInitialized = false;
    }
}
