using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Vortex ratios over a rolling window of transitions. The first bar supplies
/// the previous extremes and close, so a period of N needs N + 1 bars.
/// </summary>
public sealed class VortexIndicator : Indicator
{
    public const int DefaultPeriod = 14;

    private readonly RollingWindow _positive;
    private readonly RollingWindow _negative;
    private readonly RollingWindow _ranges;
    private decimal _lastHigh;
    private decimal _lastLow;
    private decimal _lastClose;

    public VortexIndicator(int period = DefaultPeriod)
        : base($"VORTEX({period})")
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _positive = new RollingWindow(period);
        _negative = new RollingWindow(period);
        _ranges = new RollingWindow(period);
    }

    public int Period => _ranges.Capacity;

    /// <summary>VI+, the sum of absolute high-to-prior-low moves divided by total true range.</summary>
    public decimal Positive { get; private set; }

    /// <summary>VI-, the sum of absolute low-to-prior-high moves divided by total true range.</summary>
    public decimal Negative { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        if (HasInputs)
        {
            _positive.Add(Math.Abs(high - _lastLow));
            _negative.Add(Math.Abs(low - _lastHigh));
            _ranges.Add(Math.Max(high, _lastClose) - Math.Min(low, _lastClose));

            IsInitialized = _ranges.IsFull;
            if (IsInitialized)
            {
                decimal range = _ranges.Sum;
                Positive = range == 0m ? 0m : _positive.Sum / range;
                Negative = range == 0m ? 0m : _negative.Sum / range;
            }
        }

        _lastHigh = high;
        _lastLow = low;
        _lastClose = close;
        HasInputs = true;
    }

    public override void Reset()
    {
        base.Reset();
        _positive.Clear();
        _negative.Clear();
        _ranges.Clear();
        _lastHigh = _lastLow = _lastClose = 0m;
        Positive = Negative = 0m;
    }
}
