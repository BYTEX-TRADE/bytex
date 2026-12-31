using System.Numerics;

namespace Bytex.Core.Model.Primitives;

/// <summary>Average execution price, retaining precision even when the intermediate notional cannot fit a decimal.</summary>
internal static class FillPrice
{
    internal static decimal Average(decimal left, decimal leftSize, decimal right, decimal rightSize, bool inverse = false)
    {
        if (leftSize == 0m || left == right) { return right; }
        if (rightSize == 0m) { return left; }

        // Ordinary linear fills need only two decimal products. Use this path only if their
        // coefficients and sum fit without dropping any significant digits.
        if (!inverse && Scale(left) + Scale(leftSize) <= 28 && Small(left) && Small(leftSize) && Small(right) && Small(rightSize)
            && Scale(left) + Scale(leftSize) == Scale(right) + Scale(rightSize))
        {
            return ((left * leftSize) + (right * rightSize)) / (leftSize + rightSize);
        }

        // At a common scale the harmonic mean can be evaluated without first
        // rounding either reciprocal. Both ratios below produce price * 10^scale.
        int scale = Math.Max(Scale(left), Scale(right));
        int sizeScale = Math.Max(Scale(leftSize), Scale(rightSize));
        BigInteger a = Units(left, scale), b = Units(right, scale);
        BigInteger q = Units(leftSize, sizeScale), r = Units(rightSize, sizeScale);
        BigInteger numerator = inverse ? (q + r) * a * b : q * a + r * b;
        BigInteger denominator = inverse ? q * b + r * a : q + r;
        return Rounded(numerator, denominator * BigInteger.Pow(10, scale));
    }

    private static int Scale(decimal value) => value.Scale;

    private static bool Small(decimal value)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        return bits[2] == 0 && (uint)bits[1] < (1u << 15);
    }

    private static BigInteger Units(decimal value, int scale)
    {
        Span<int> bits = stackalloc int[4];
        decimal.GetBits(value, bits);
        BigInteger coefficient = ((BigInteger)(uint)bits[2] << 64) | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0];
        return (value < 0m ? -coefficient : coefficient) * BigInteger.Pow(10, scale - Scale(value));
    }

    private static decimal Rounded(BigInteger numerator, BigInteger denominator)
    {
        bool negative = numerator.Sign * denominator.Sign < 0;
        numerator = BigInteger.Abs(numerator) * BigInteger.Pow(10, 28);
        denominator = BigInteger.Abs(denominator);
        for (int scale = 28; scale >= 0; scale--, denominator *= 10)
        {
            BigInteger units = BigInteger.DivRem(numerator, denominator, out BigInteger remainder);
            if (2 * remainder > denominator || (2 * remainder == denominator && !units.IsEven)) { units++; }
            if (units >> 96 != 0) { continue; }
            return new decimal((int)(uint)(units & uint.MaxValue), (int)(uint)((units >> 32) & uint.MaxValue),
                (int)(uint)(units >> 64), negative, (byte)scale);
        }
        throw new OverflowException("Average execution price is outside the decimal range.");
    }
}
