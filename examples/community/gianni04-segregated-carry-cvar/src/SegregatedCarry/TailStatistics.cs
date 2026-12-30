namespace SegregatedCarry;

/// <summary>
/// Order statistics in pure decimal. Convention, for n losses sorted ascending x(1..n) and confidence a:
/// VaR = x(k) with k = ceil(n*a), the smallest loss whose empirical distribution function reaches a;
/// CVaR = Acerbi-Tasche expected shortfall = [ sum of x(i) for i &gt; k + (k - n*a) * x(k) ] / (n*(1-a)),
/// i.e. the mean of the worst (1-a) probability mass, the loss at the quantile entering with its fractional weight.
/// </summary>
public static class TailStatistics
{
    public static decimal[] Sorted(IEnumerable<decimal> values)
    {
        decimal[] x = values.ToArray();
        Array.Sort(x);
        return x;
    }

    public static decimal ValueAtRisk(IReadOnlyList<decimal> ascending, decimal confidence) =>
        ascending.Count == 0 ? 0m : ascending[Rank(ascending.Count, confidence) - 1];

    public static decimal ExpectedShortfall(IReadOnlyList<decimal> ascending, decimal confidence)
    {
        int n = ascending.Count;
        if (n == 0)
        {
            return 0m;
        }

        int k = Rank(n, confidence);
        decimal sum = (k - (n * confidence)) * ascending[k - 1];
        for (int i = k; i < n; i++)
        {
            sum += ascending[i];
        }

        return sum / (n * (1m - confidence));
    }

    private static int Rank(int n, decimal confidence) => Math.Clamp((int)decimal.Ceiling(n * confidence), 1, n);
}
