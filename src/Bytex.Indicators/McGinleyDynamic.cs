// SPDX-License-Identifier: Apache-2.0
using Bytex.Core.Indicators;

namespace Bytex.Indicators;

// McGinley Dynamic: a trend-following moving average whose smoothing factor
// adapts to the ratio of price to the previous value, so it tracks fast
// markets more closely and filters noise in slow ones.
// MD_t = MD_{t-1} + (P_t - MD_{t-1}) / (N x (P_t / MD_{t-1})^4), seeded with
// the simple moving average of the first Period values.
public sealed class McGinleyDynamic : MovingAverage
{
    private decimal _seedSum;

    public McGinleyDynamic(int period = DefaultPeriod, PriceType priceType = PriceType.Close)
        : base(period, priceType)
    {
    }

    public override string Name => $"MD({Period})";

    public override void UpdateRaw(decimal input)
    {
        base.UpdateRaw(input);

        if (Count <= Period)
        {
            _seedSum += input;
            Value = _seedSum / Count;
            return;
        }

        if (Value == 0m)
        {
            Value = input;
            return;
        }

        decimal ratio = input / Value;
        decimal ratioSquared = ratio * ratio;
        Value += (input - Value) / (Period * ratioSquared * ratioSquared);
    }

    public override void Reset()
    {
        base.Reset();
        _seedSum = 0m;
    }
}
