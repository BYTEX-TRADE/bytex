namespace Slx202.VolMomentum;

/// <summary>The policy uses the last complete panel and never reads an execution bar.</summary>
internal sealed class RiskBudget(Settings settings)
{
    private const int Assets = 4;
    private const int Week = 42;
    private const int Month = 4 * Week;
    private readonly Queue<decimal[]> _history = new(Month + 1);
    private readonly decimal[] _mean = new decimal[Assets];
    private readonly decimal[,] _covariance = new decimal[Assets, Assets];

    public decimal[] Last { get; private set; } = [];
    public bool Ready => _history.Count == Month + 1;

    public void Observe(decimal[] close)
    {
        if (Last.Length != 0)
        {
            decimal gain = settings.UpdateRate;
            Span<decimal> residuals = stackalloc decimal[Assets];
            for (int i = 0; i < Assets; i++)
            {
                residuals[i] = close[i] / Last[i] - 1m - _mean[i];
                _mean[i] += gain * residuals[i];
            }

            // All residuals use the old means. Weighted central covariance, including cross terms.
            for (int i = 0; i < Assets; i++)
            {
                for (int j = 0; j <= i; j++)
                {
                    decimal next = (1m - gain) * (_covariance[i, j] + gain * residuals[i] * residuals[j]);
                    _covariance[i, j] = _covariance[j, i] = next;
                }
            }
        }

        if (Ready)
        {
            _history.Dequeue();
        }

        Last = (decimal[])close.Clone();
        _history.Enqueue(Last);
    }

    public decimal[] Targets(decimal drawdown, out decimal brake)
    {
        decimal stress = Math.Clamp((drawdown - settings.DrawdownStart) /
                                    (settings.DrawdownEnd - settings.DrawdownStart), 0m, 1m);
        brake = settings.Throttle ? 1m - 0.75m * stress : 1m;
        decimal[] weights = new decimal[Assets];
        decimal[] month = _history.Peek();
        decimal[] week = _history.ElementAt(Month - Week);

        // Normalize across all four names first. Failed trend tests send their share to cash.
        for (int i = 0; i < Assets; i++)
        {
            weights[i] = 1m / Math.Max(_covariance[i, i], 0.000001m);
        }

        decimal total = weights.Sum();
        for (int i = 0; i < Assets; i++)
        {
            decimal participation = Last[i] <= month[i] ? 0m : Last[i] > week[i] ? 1m : 0.5m;
            weights[i] = participation * weights[i] / total;
        }

        decimal variance = 0m;
        for (int i = 0; i < Assets; i++)
        {
            for (int j = 0; j < Assets; j++)
            {
                variance += weights[i] * _covariance[i, j] * weights[j];
            }
        }

        // Moreira-Muir style inverse variance scaling. A volatility target would take a square root.
        decimal risk = settings.AnnualScale * settings.AnnualScale;
        decimal exposure = variance <= 0 ? 0m : Math.Min(0.90m, risk / (2190m * variance));
        for (int i = 0; i < Assets; i++)
        {
            weights[i] = brake * Math.Min(0.35m, exposure * weights[i]);
        }

        return weights;
    }

    public decimal BufferedUnits(int i, decimal units, decimal nav, decimal target, decimal brake)
    {
        if (target == 0m)
        {
            return 0m;
        }

        // Project current weight onto the interval. A breach trades to the near edge, not the midpoint.
        decimal band = settings.Buffer * (1m + 2m * target) * brake;
        decimal current = units * Last[i] / nav;
        decimal lower = Math.Max(0m, target - band);
        decimal upper = Math.Min(0.35m * brake, target + band);
        decimal projected = Math.Clamp(current, lower, upper);
        return projected == current ? units : nav * projected / Last[i];
    }
}
