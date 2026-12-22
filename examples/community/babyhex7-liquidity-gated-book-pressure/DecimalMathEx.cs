namespace Babyhex7.LiquidityGatedBookPressure;

/// <summary>Square root and sample statistics in <see cref="decimal"/>, so no binary floating point reaches a size or a price.</summary>
public static class DecimalMathEx
{
    /// <summary>Newton's method; exact to the 28th significant digit for the magnitudes used here.</summary>
    public static decimal Sqrt(decimal value)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value);
        if (value == 0m)
        {
            return 0m;
        }

        decimal x = value > 1m ? value / 2m : 1m;
        for (int i = 0; i < 100; i++)
        {
            decimal next = (x + value / x) / 2m;
            if (next == x)
            {
                break;
            }

            x = next;
        }

        return x;
    }

    /// <summary>Median; the mean of the two middle values for an even count. Zero for an empty list.</summary>
    public static decimal Median(IReadOnlyList<decimal> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            return 0m;
        }

        List<decimal> sorted = [.. values];
        sorted.Sort();
        int mid = sorted.Count / 2;
        return sorted.Count % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2m;
    }

    /// <summary>Sample standard deviation (n - 1). Zero for fewer than two values.</summary>
    public static decimal StdDev(IReadOnlyList<decimal> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        int n = values.Count;
        if (n < 2)
        {
            return 0m;
        }

        decimal mean = 0m;
        foreach (decimal v in values)
        {
            mean += v;
        }

        mean /= n;
        decimal sum = 0m;
        foreach (decimal v in values)
        {
            decimal d = v - mean;
            sum += d * d;
        }

        return Sqrt(sum / (n - 1));
    }
}
