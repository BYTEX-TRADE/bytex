using Bytex.Core.Model;
using Bytex.Core.Model.Primitives;

namespace Bytex.Indicators;

/// <summary>
/// Rolling drawdown from the highest value seen inside the window, in percent,
/// with a breach flag at a caller-chosen threshold. A risk/audit guard rather
/// than a signal: it answers "how far below the recent peak are we, and is
/// that past the limit I set?" so a strategy can stop adding risk instead of
/// discovering the drawdown in the post-trade report.
/// </summary>
public sealed class DrawdownGuard : Indicator
{
    /// <summary>The window and threshold this indicator is conventionally used with.</summary>
    public const int DefaultPeriod = 100;

    /// <summary>The window and threshold this indicator is conventionally used with.</summary>
    public const decimal DefaultThresholdPercent = 5m;

    private readonly RollingWindow _window;
    private readonly decimal _thresholdPercent;

    public DrawdownGuard(int period = DefaultPeriod, decimal thresholdPercent = DefaultThresholdPercent, PriceType priceType = PriceType.Last)
        : base(FormattableString.Invariant($"DDGUARD({period},{thresholdPercent})"), priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(thresholdPercent, 0m);
        _window = new RollingWindow(period);
        _thresholdPercent = thresholdPercent;
    }

    public int Period => _window.Capacity;

    public decimal ThresholdPercent => _thresholdPercent;

    /// <summary>Highest value inside the current window.</summary>
    public decimal Peak { get; private set; }

    /// <summary>Drawdown from <see cref="Peak"/> to the latest value, in percent. Never negative.</summary>
    public decimal Value { get; private set; }

    /// <summary>True once <see cref="Value"/> reaches the threshold. Only meaningful once initialized.</summary>
    public bool Breached => IsInitialized && Value >= _thresholdPercent;

    public override void UpdateRaw(decimal value)
    {
        _window.Add(value);
        HasInputs = true;
        Peak = _window.Max();
        // A non-positive peak (degenerate input) has no meaningful percentage drawdown.
        Value = Peak <= 0m ? 0m : (Peak - value) / Peak * Scales.Percent;
        IsInitialized = _window.IsFull;
    }

    public override void Reset()
    {
        base.Reset();
        _window.Clear();
        Peak = 0m;
        Value = 0m;
    }
}
