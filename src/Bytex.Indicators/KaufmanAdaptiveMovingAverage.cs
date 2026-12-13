using Bytex.Core.Model;
using Bytex.Core.Model.Data;

namespace Bytex.Indicators;

/// <summary>
/// Kaufman's Adaptive Moving Average. The smoothing constant interpolates between the fast and the slow
/// EMA constants by an efficiency ratio, and that interpolation is squared before it is applied, so a
/// noisy price path barely moves the average while a one-way path moves it quickly.
/// </summary>
/// <remarks>
/// Seeded with the mean of the first <see cref="Lookback"/> inputs: <see cref="IsInitialized"/> turns true
/// on that input and the first adaptive value arrives on the next one. Efficiency is the absolute change
/// over the lookback divided by the sum of the absolute changes in the same window, so a window that moved
/// nowhere has efficiency 0.
/// </remarks>
public sealed class KaufmanAdaptiveMovingAverage : Indicator
{
    public const int DefaultLookback = 10;
    public const int DefaultFastPeriod = 2;
    public const int DefaultSlowPeriod = 30;

    private readonly Queue<decimal> _prices = new();
    private readonly decimal _fastConstant;
    private readonly decimal _slowConstant;
    private decimal _seedSum;

    public KaufmanAdaptiveMovingAverage(
        int lookback = DefaultLookback,
        int fastPeriod = DefaultFastPeriod,
        int slowPeriod = DefaultSlowPeriod,
        PriceType priceType = PriceType.Last)
        : base($"KAMA({lookback})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(lookback, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(slowPeriod, 1);
        Lookback = lookback;
        FastPeriod = fastPeriod;
        SlowPeriod = slowPeriod;
        _fastConstant = 2m / (fastPeriod + 1);
        _slowConstant = 2m / (slowPeriod + 1);
    }

    /// <summary>Inputs used both for the efficiency ratio and for the seed window.</summary>
    public int Lookback { get; }

    public int FastPeriod { get; }

    public int SlowPeriod { get; }

    public decimal Value { get; private set; }

    /// <summary>Efficiency ratio of the last update, 0 to 1.</summary>
    public decimal Efficiency { get; private set; }

    public int Count { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        _prices.Enqueue(value);
        while (_prices.Count > Lookback + 1)
        {
            _prices.Dequeue();
        }

        Count++;
        HasInputs = true;

        if (Count <= Lookback)
        {
            _seedSum += value;
            Efficiency = 0m;
            if (Count == Lookback)
            {
                Value = _seedSum / Lookback;
                IsInitialized = true;
            }

            return;
        }

        decimal oldest = 0m;
        decimal previous = 0m;
        decimal volatility = 0m;
        bool first = true;
        foreach (decimal price in _prices)
        {
            if (first)
            {
                oldest = price;
                previous = price;
                first = false;
                continue;
            }

            volatility += Math.Abs(price - previous);
            previous = price;
        }

        decimal newest = previous;
        Efficiency = volatility == 0m ? 0m : Math.Abs(newest - oldest) / volatility;

        decimal constant = Efficiency * (_fastConstant - _slowConstant) + _slowConstant;
        constant *= constant;
        Value += constant * (newest - Value);
    }

    public override void Reset()
    {
        base.Reset();
        _prices.Clear();
        _seedSum = 0m;
        Value = 0m;
        Efficiency = 0m;
        Count = 0;
    }
}
