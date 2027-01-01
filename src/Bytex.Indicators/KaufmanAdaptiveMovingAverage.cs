using System.Numerics;
using Bytex.Core.Model;

namespace Bytex.Indicators;

/// <summary>Kaufman adaptive moving average, seeded by the last price before the first full interval.</summary>
public sealed class KaufmanAdaptiveMovingAverage : MovingAverage
{
    private readonly BigInteger[] _prices;
    private readonly decimal _slow;
    private readonly decimal _spread;
    private BigInteger _travel;
    private int _next;

    public KaufmanAdaptiveMovingAverage(int period = 10, int fastPeriod = 2, int slowPeriod = 30, PriceType priceType = PriceType.Last)
        : base("KAMA", period, priceType)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(fastPeriod, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(slowPeriod, fastPeriod);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(period, Array.MaxLength);
        _prices = new BigInteger[period];
        _slow = 2m / (1m + slowPeriod);
        _spread = 2m / (1m + fastPeriod) - _slow;
    }

    public override void UpdateRaw(decimal value)
    {
        // Track absolute changes in units of 1e-28 so a large outgoing move
        // cannot wipe out a tiny price change still inside the window.
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        BigInteger mantissa = (((BigInteger)(uint)bits[2] << 32) + (uint)bits[1] << 32) + (uint)bits[0];
        BigInteger price = (bits[3] < 0 ? -mantissa : mantissa) * BigInteger.Pow(10, 28 - value.Scale);
        int after = (_next + 1) % Period;
        BigInteger previous = _prices[_next == 0 ? Period - 1 : _next - 1];
        BigInteger travel = HasInputs ? _travel + BigInteger.Abs(price - previous) : BigInteger.Zero;
        decimal result = value;
        bool ready = Count == Period;
        if (ready)
        {
            BigInteger oldest = _prices[_next];
            BigInteger move = BigInteger.Abs(price - oldest);
            decimal efficiency = travel.IsZero ? 0m : (decimal)(move * (BigInteger)1e28m / travel) / 1e28m;
            decimal gain = _slow + efficiency * _spread;
            decimal weight = gain * gain;
            result = (value < 0m) == (Value < 0m)
                ? Value + weight * (value - Value)
                : (1m - weight) * Value + weight * value;
            travel -= BigInteger.Abs((Period == 1 ? price : _prices[after]) - oldest);
        }

        _travel = travel;
        _prices[_next] = price;
        _next = after;
        if (!ready)
        {
            Count++;
        }

        Value = result;
        HasInputs = true;
        IsInitialized = ready;
    }

    public override void Reset()
    {
        base.Reset();
        Array.Clear(_prices);
        _next = 0;
        _travel = BigInteger.Zero;
    }
}
