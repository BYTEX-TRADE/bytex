using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>Mean seed followed by efficiency-weighted smoothing over Period price changes.</summary>
public sealed class KaufmanAdaptiveMovingAverage : MovingAverage
{
    private readonly RollingWindow _prices;
    private readonly RollingWindow _steps;
    private readonly decimal _slow;
    private readonly decimal _spread;

    public KaufmanAdaptiveMovingAverage(int period = 10, int fast = 2, int slow = 30, PriceType priceType = PriceType.Last)
        : base("KAMA", period, priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fast, 1);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(slow, fast);
        _slow = 2m / (slow + 1m);
        _spread = 2m / (fast + 1m) - _slow;
        _prices = new(period);
        _steps = new(period);
    }

    public override void UpdateRaw(decimal value)
    {
        // Read the outgoing endpoint before rotating either window.
        RollingWindow.Pending prices = _prices.PrepareForAverage(value);
        decimal change = HasInputs ? Math.Abs(value - _prices.Latest) : 0m;
        RollingWindow.Pending steps = _steps.Prepare(change);
        decimal next = prices.Average;
        if (_prices.IsFull)
        {
            decimal path = _steps.Total.Replace(new WindowTotal(_steps.Oldest), change).Divide(1);
            decimal efficiency = path == 0m ? 0m : Math.Abs(value - _prices.Oldest) / path;
            decimal alpha = _slow + _spread * efficiency;
            next = Value + alpha * alpha * (value - Value);
        }

        prices.Commit();
        steps.Commit();
        Value = next;
        Count = _prices.Count;
        HasInputs = true;
        IsInitialized = _prices.IsFull;
    }

    public override void Reset()
    {
        base.Reset();
        _prices.Clear();
        _steps.Clear();
    }
}
