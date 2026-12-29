using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Vortex ratios over the last <see cref="Period"/> transitions. The first bar
/// supplies the previous high, low and close. A flat window reports two zeros.
/// </summary>
public sealed class VortexIndicator : Indicator
{
    public const int DefaultPeriod = 14;

    private readonly Prices[] _ends;
    private Prices _start;
    private Prices _last;
    private Sums _sums;
    private int _head;
    private int _count;

    public VortexIndicator(int period = DefaultPeriod)
        : base(FormattableString.Invariant($"VORTEX({period})"))
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        _ends = new Prices[period];
    }

    public int Period => _ends.Length;

    /// <summary>Sum of absolute high-to-previous-low moves divided by total true range.</summary>
    public decimal Plus { get; private set; }

    /// <summary>Sum of absolute low-to-previous-high moves divided by total true range.</summary>
    public decimal Minus { get; private set; }

    public override void Update(Bar bar) => Update(bar.High.Value, bar.Low.Value, bar.Close.Value);

    public override void UpdateRaw(decimal value) => Update(value, value, value);

    public void Update(decimal high, decimal low, decimal close)
    {
        Prices next = new(high, low, close);
        if (!HasInputs)
        {
            _start = _last = next;
            HasInputs = true;
            return;
        }

        // Each slot holds the end of a transition. Evicting the first
        // transition makes its end the starting point of the next one.
        Sums sums = _sums;
        if (IsInitialized)
        {
            sums = sums.Adjust(_start, _ends[_head], remove: true);
        }
        sums = sums.Adjust(_last, next, remove: false);

        // An unrepresentable ratio must leave both lines and the ring intact.
        bool ready = IsInitialized || _count == Period - 1;
        decimal plus = ready ? sums.Plus.RatioOrZero(sums.Range) : 0m;
        decimal minus = ready ? sums.Minus.RatioOrZero(sums.Range) : 0m;

        if (IsInitialized)
        {
            _start = _ends[_head];
        }
        else
        {
            _count++;
        }

        _ends[_head] = _last = next;
        _head = (_head + 1) % Period;
        _sums = sums;
        Plus = plus;
        Minus = minus;
        IsInitialized = ready;
    }

    public override void Reset()
    {
        base.Reset();
        _start = _last = default;
        _sums = default;
        _head = _count = 0;
        Plus = Minus = 0m;
    }

    private readonly record struct Prices(decimal High, decimal Low, decimal Close);

    private readonly record struct Sums(WindowTotal Plus, WindowTotal Minus, WindowTotal Range)
    {
        internal Sums Adjust(Prices from, Prices to, bool remove)
        {
            // True range is the span of the new bar and the previous close.
            decimal top = Math.Max(to.High, from.Close);
            decimal bottom = Math.Min(to.Low, from.Close);
            return new Sums(
                AdjustSpan(Plus, to.High, from.Low, remove),
                AdjustSpan(Minus, to.Low, from.High, remove),
                AdjustSpan(Range, top, bottom, remove));
        }

        private static WindowTotal AdjustSpan(WindowTotal total, decimal a, decimal b, bool remove)
        {
            // Pass both endpoints to the exact accumulator. Even a single
            // precomputed decimal difference can discard a small tick.
            decimal min = Math.Min(a, b);
            decimal max = Math.Max(a, b);
            return remove
                ? total.Replace(new WindowTotal(max), min)
                : total.Replace(new WindowTotal(min), max).CompactIfPossible();
        }
    }
}
