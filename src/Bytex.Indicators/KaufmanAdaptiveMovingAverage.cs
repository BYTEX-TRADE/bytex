using System.Globalization;
using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>Kaufman's adaptive moving average, seeded with the first full window's mean.</summary>
public sealed class KaufmanAdaptiveMovingAverage : MovingAverage
{
    public const int DefaultLookback = 10;
    public const int DefaultFastPeriod = 2;
    public const int DefaultSlowPeriod = 30;

    private readonly RollingWindow _prices;
    private readonly RollingWindow _changes;
    private readonly decimal _slow;
    private readonly decimal _spread;

    public KaufmanAdaptiveMovingAverage(
        int period = DefaultLookback,
        int fastPeriod = DefaultFastPeriod,
        int slowPeriod = DefaultSlowPeriod,
        PriceType priceType = PriceType.Last)
        : base(period, string.Create(CultureInfo.InvariantCulture, $"KAMA({period},{fastPeriod},{slowPeriod})"), priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(slowPeriod, 1);
        _prices = new RollingWindow(period);
        _changes = new RollingWindow(period);
        _slow = 2m / (slowPeriod + 1m);
        _spread = 2m / (fastPeriod + 1m) - _slow;
    }

    public override void UpdateRaw(decimal value)
    {
        if (HasInputs)
        {
            _changes.Add(Math.Abs(value - _prices.Latest));
        }

        // The outgoing price is the start of the path of Period changes ending at value.
        decimal start = _prices.Oldest;
        _prices.Add(value);
        Count++;
        HasInputs = true;
        if (!IsInitialized)
        {
            Value = _prices.Average;
            IsInitialized = _prices.IsFull;
            return;
        }

        decimal efficiency = _changes.Sum == 0m ? 0m : Math.Abs(value - start) / _changes.Sum;
        decimal alpha = _slow + efficiency * _spread;
        Value += alpha * alpha * (value - Value);
    }

    public override void Reset()
    {
        base.Reset();
        _prices.Clear();
        _changes.Clear();
    }
}
