using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Indicators;

namespace Slx202.SessionVol;

internal readonly record struct Opening(decimal High, decimal Low, decimal RangeUnit);

internal sealed class SessionHistory
{
    public const long Hour = UnixNanos.NanosPerHour;
    private readonly Queue<Bar> _prior = new(25);
    private long _last;

    public Opening? Setup { get; private set; }
    public bool Gap { get; private set; }

    // A close stamped 08:00 is the eighth observation of the session starting at 00:00.
    public static int Slot(long now) => (int)((now / Hour - 1) % 8) + 1;

    public bool Advance(Bar bar, decimal compression)
    {
        long time = bar.EventTime.Value;
        if (bar.IsRevision || time <= _last || time % Hour != 0 || bar.Low.Value <= 0m ||
            bar.High.Value < bar.Close.Value || bar.Low.Value > bar.Close.Value)
        {
            return false;
        }

        Gap = _last != 0 && time - _last != Hour;
        if (Gap)
        {
            _prior.Clear();
            Setup = null;
        }

        if (Slot(time) == 1)
        {
            // The first hour contributes to the opening range only. The regime ends at the session open.
            Setup = Measure(bar, compression);
        }

        if (_prior.Count == 25)
        {
            _prior.Dequeue();
        }

        _prior.Enqueue(bar);
        _last = time;
        return true;
    }

    private Opening? Measure(Bar first, decimal compression)
    {
        if (_prior.Count < 25)
        {
            return null;
        }

        Bar[] window = _prior.ToArray();
        decimal squares = 0m;
        for (int i = 1; i < window.Length; i++)
        {
            decimal change = window[i].Close.Value / window[i - 1].Close.Value - 1m;
            squares += change * change;
        }

        decimal sigma = DecimalMath.Sqrt(squares / 3m);
        decimal unit = window[^1].Close.Value * sigma;
        Bar[] previous = window[^8..];
        decimal range = previous.Max(b => b.High.Value) - previous.Min(b => b.Low.Value);
        decimal width = first.High.Value - first.Low.Value;
        if (sigma is < 0.004m or > 0.06m || range > compression * unit || width <= 0m || width > unit)
        {
            return null;
        }

        return new Opening(first.High.Value, first.Low.Value, unit);
    }
}
