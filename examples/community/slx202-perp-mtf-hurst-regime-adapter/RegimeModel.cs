using Bytex.Core.Model.Data;
using Bytex.Core.Model.Primitives;
using Bytex.Indicators;

namespace Slx202.PerpHurstRegime;

internal enum Regime { Waiting, Trend, Fade }

/// <summary>Bounded state for two independent clocks. Read a signal only after its timestamp.</summary>
internal sealed class RegimeModel
{
    private const int Week = 7 * 24;
    private const int Horizon = 4;
    private const int Day = 24;
    private const long Hour = UnixNanos.NanosPerHour;
    private readonly Queue<double> _returns = new(Week);
    private readonly Queue<decimal> _prices = new(Day);
    private readonly Queue<Bar> _range = new(Day / Horizon);
    private readonly AverageTrueRange _atr = new(Day);
    private decimal _previousZ;
    private decimal _rangeClose;

    public Regime Mode { get; private set; }
    public long HourStamp { get; private set; }
    public long RangeStamp { get; private set; }
    public decimal Close { get; private set; }
    public decimal Atr => _atr.Value;
    public decimal Center { get; private set; }
    public decimal BrokenLevel { get; private set; }
    public int BreakDirection { get; private set; }
    public int FadeDirection { get; private set; }

    public bool IsRangeDecision => HourStamp > 0 && HourStamp % (Horizon * Hour) == 0;

    public void RecordRange(Bar bar)
    {
        CheckStamp(bar, RangeStamp, Horizon * Hour);
        RangeStamp = bar.EventTime.Value;
        _rangeClose = bar.Close.Value;
        BreakDirection = 0;
        if (_range.Count == Day / Horizon)
        {
            decimal high = _range.Max(b => b.High.Value);
            decimal low = _range.Min(b => b.Low.Value);
            BreakDirection = bar.Close.Value > high ? 1 : bar.Close.Value < low ? -1 : 0;
            BrokenLevel = BreakDirection > 0 ? high : low;
            _range.Dequeue();
        }

        _range.Enqueue(bar);
    }

    public void CheckHour(Bar bar)
    {
        CheckStamp(bar, HourStamp, Hour);
        if (IsRangeDecision && (RangeStamp != HourStamp || _rangeClose != Close))
        {
            throw new InvalidOperationException("The prior four-hour close is missing or disagrees with the hourly feed.");
        }
    }

    public void RecordHour(Bar bar)
    {
        HourStamp = bar.EventTime.Value;
        decimal price = bar.Close.Value;
        _atr.Update(bar);
        if (Close > 0)
        {
            if (_returns.Count == Week)
            {
                _returns.Dequeue();
            }

            _returns.Enqueue(Math.Log((double)(price / Close)));
        }

        Close = price;
        if (_returns.Count == Week)
        {
            double vr = VarianceRatio();
            // Keep the last classification inside the band to avoid repeated flips near VR = 1.
            Mode = !double.IsFinite(vr) ? Regime.Waiting :
                vr > 1.10 ? Regime.Trend : vr < 0.90 ? Regime.Fade : Mode;
        }

        FadeDirection = 0;
        if (_prices.Count == Day)
        {
            // The stretch is out of sample relative to its own mean and standard deviation.
            Center = _prices.Average();
            decimal sum = _prices.Sum(p => (p - Center) * (p - Center));
            decimal z = sum == 0 ? 0 : (price - Center) / DecimalMath.Sqrt(sum / (Day - 1));
            FadeDirection = _previousZ <= -2 && z is > -2 and <= -1 ? 1 :
                _previousZ >= 2 && z is < 2 and >= 1 ? -1 : 0;
            _previousZ = z;
            _prices.Dequeue();
        }

        _prices.Enqueue(price);
    }

    // Lo-MacKinlay overlapping variance ratio, including the finite-sample correction.
    // Re-centering one week's log returns avoids subtracting nearly equal rolling sums of squares.
    private double VarianceRatio()
    {
        double mean = _returns.Average();
        Span<double> prefix = stackalloc double[Week + 1];
        prefix[0] = 0;
        int i = 0;
        double one = 0;
        double multi = 0;
        foreach (double r in _returns)
        {
            double x = r - mean;
            one += x * x;
            prefix[i + 1] = prefix[i] + x;
            i++;
            if (i >= Horizon)
            {
                double block = prefix[i] - prefix[i - Horizon];
                multi += block * block;
            }
        }

        double m = Horizon * (Week - Horizon + 1) * (1.0 - (double)Horizon / Week);
        return one <= 1e-24 ? double.NaN : (multi / m) / (one / (Week - 1));
    }

    private static void CheckStamp(Bar bar, long previous, long step)
    {
        long time = bar.EventTime.Value;
        if (bar.IsRevision || bar.Close.Value <= 0 || time <= 0 || time % step != 0 ||
            (previous != 0 && time - previous != step))
        {
            throw new InvalidOperationException($"Expected consecutive finalized UTC bars. Check {bar.CandleSeries} at {bar.EventTime}.");
        }
    }
}
