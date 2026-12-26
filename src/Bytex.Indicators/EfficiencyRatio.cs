using Bytex.Core.Indicators;

namespace Bytex.Indicators;

/// <summary>
/// Efficiency Ratio (Kaufman): the absolute net price change over <see cref="Period"/>
/// steps divided by the sum of the absolute one-step changes over the same span.
/// The value lies in [0, 1]: 1 is a perfectly directional move, values near 0 are
/// choppy or sideways, and a flat window reads 0. It is the trend-quality term of
/// Kaufman's Adaptive Moving Average, exposed on its own so strategies can gate
/// entries on how efficiently price is trending.
/// </summary>
public sealed class EfficiencyRatio : Indicator
{
    public const int DefaultPeriod = 10;

    private readonly RollingWindow _prices;

    public EfficiencyRatio(int period = DefaultPeriod, PriceType priceType = PriceType.Last)
        : base($"ER({period})", priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 1);
        Period = period;
        _prices = new RollingWindow(period + 1);
    }

    public int Period { get; }

    /// <summary>Efficiency ratio in [0, 1]; 0 until <see cref="Period"/> + 1 inputs arrive.</summary>
    public decimal Value { get; private set; }

    public override void UpdateRaw(decimal value)
    {
        HasInputs = true;
        _prices.Add(value);
        if (!_prices.IsFull)
        {
            return;
        }

        decimal volatility = 0m;
        for (int i = 1; i < _prices.Count; i++)
        {
            volatility += Math.Abs(_prices[i] - _prices[i - 1]);
        }

        Value = volatility == 0m
            ? 0m
            : Math.Abs(_prices.Latest - _prices.Oldest) / volatility;
        IsInitialized = true;
    }

    public override void Reset()
    {
        base.Reset();
        _prices.Clear();
        Value = 0m;
    }
}
