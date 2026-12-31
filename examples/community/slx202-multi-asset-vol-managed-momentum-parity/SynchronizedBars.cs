using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;

namespace Slx202.VolMomentum;

/// <summary>At most one pending timestamp. Never carry a close across a missing peer.</summary>
internal sealed class SynchronizedBars(CandleSeries[] series)
{
    public const long Step = 4 * UnixNanos.NanosPerHour;
    private readonly bool[] _seen = new bool[series.Length];
    private long _pending;
    private long _completed;
    private int _received;

    public decimal[] Closes { get; } = new decimal[series.Length];
    public bool Gap { get; private set; }

    public bool Accept(Bar bar)
    {
        int slot = Array.IndexOf(series, bar.CandleSeries);
        long time = bar.EventTime.Value;
        if (slot < 0 || bar.IsRevision || bar.Close.Value <= 0 || time % Step != 0 ||
            time <= _completed || time < _pending)
        {
            return false;
        }

        if (time != _pending)
        {
            _pending = time;
            _received = 0;
            Array.Clear(_seen);
        }

        if (_seen[slot])
        {
            return false;
        }

        _seen[slot] = true;
        Closes[slot] = bar.Close.Value;
        if (++_received < series.Length)
        {
            return false;
        }

        Gap = _completed != 0 && time - _completed != Step;
        _completed = time;
        return true;
    }
}
