namespace Renxlice.VpinKellyGuard;

/// <summary>
/// Deterministic fixed-point <see cref="decimal"/> math helpers with zero <see cref="double"/> or <see cref="float"/> usage.
/// </summary>
public static class DecimalMath
{
    private const decimal SqrtTolerance = 0.000000000000000000000001m; // 1e-24
    private const int MaxSqrtIterations = 64;

    public static decimal Clamp(decimal value, decimal min, decimal max)
    {
        if (min > max)
        {
            throw new ArgumentException("Minimum bound must not exceed maximum bound.", nameof(min));
        }

        if (value < min)
        {
            return min;
        }

        return value > max ? max : value;
    }

    public static decimal SafeDivide(decimal numerator, decimal denominator, decimal fallback = 0m) =>
        denominator == 0m ? fallback : numerator / denominator;

    /// <summary>
    /// Computes the non-negative square root of a <see cref="decimal"/> via Newton-Raphson iteration
    /// strictly in fixed-point arithmetic.
    /// </summary>
    public static decimal Sqrt(decimal value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        if (value == 0m)
        {
            return 0m;
        }

        // Bracket initial guess by powers of 100 so convergence is fast across any magnitude.
        decimal guess = 1m;
        decimal scaled = value;
        while (scaled >= 100m)
        {
            scaled /= 100m;
            guess *= 10m;
        }

        while (scaled < 0.01m)
        {
            scaled *= 100m;
            guess /= 10m;
        }

        decimal x = guess;
        for (int i = 0; i < MaxSqrtIterations; i++)
        {
            decimal next = (x + (value / x)) / 2m;
            if (Math.Abs(next - x) <= SqrtTolerance)
            {
                return next;
            }

            x = next;
        }

        return x;
    }
}
