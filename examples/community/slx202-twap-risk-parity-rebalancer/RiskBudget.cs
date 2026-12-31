namespace Slx202.TwapParity;

/// <summary>Equal contributions to the variance of a long-only portfolio, including cross terms.</summary>
internal static class RiskBudget
{
    private const int Count = 4;

    public static decimal[] Allocate(IEnumerable<double[]> returns, decimal annualTarget, decimal grossLimit)
    {
        double[,] cov = Covariance(returns.ToArray());
        double[] x = new double[Count];
        for (int i = 0; i < Count; i++)
        {
            x[i] = 1d / Math.Sqrt(Count * cov[i, i]);
        }

        // Coordinate descent for 0.5 x' C x - sum(log(x_i)) / N. The positive
        // root solves C_ii x_i^2 + sum_{j != i}(C_ij x_j) x_i = 1/N.
        for (int sweep = 0; sweep < 100; sweep++)
        {
            for (int i = 0; i < Count; i++)
            {
                double cross = Row(cov, x, i) - cov[i, i] * x[i];
                double root = Math.Sqrt(cross * cross + 4d * cov[i, i] / Count);
                x[i] = cross >= 0d
                    ? (2d / Count) / (root + cross)
                    : (root - cross) / (2d * cov[i, i]);
            }

            double error = 0d;
            for (int i = 0; i < Count; i++)
            {
                error = Math.Max(error, Math.Abs(x[i] * Row(cov, x, i) - 1d / Count));
            }
            if (error < 1e-10)
            {
                // At the solution x' C x = 1. Scaling all weights preserves the risk shares.
                double scale = Math.Min((double)annualTarget / Math.Sqrt(6d * 365d), (double)grossLimit / x.Sum());
                return x.Select(value => (decimal)(value * scale)).ToArray();
            }
        }
        throw new InvalidOperationException("Risk budgets failed to converge.");
    }

    private static double Row(double[,] matrix, double[] x, int i)
    {
        double result = 0d;
        for (int j = 0; j < Count; j++)
        {
            result += matrix[i, j] * x[j];
        }
        return result;
    }

    private static double[,] Covariance(double[][] observations)
    {
        double[] means = new double[Count];
        for (int i = 0; i < Count; i++)
        {
            means[i] = observations.Average(r => r[i]);
        }

        double[,] cov = new double[Count, Count];
        for (int i = 0; i < Count; i++)
        {
            for (int j = 0; j <= i; j++)
            {
                double value = observations.Sum(r => (r[i] - means[i]) * (r[j] - means[j])) / (observations.Length - 1);
                // Shrink 20% toward the diagonal, with a small variance floor for a flat stream.
                cov[j, i] = cov[i, j] = i == j ? Math.Max(value, 1e-8) : 0.8d * value;
            }
        }
        return cov;
    }
}
