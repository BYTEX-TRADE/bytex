// SPDX-License-Identifier: Apache-2.0
namespace Slx202.EthBtcPairs;

/// <summary>Statistics of a complete rolling window, including the newest synchronized close.</summary>
internal readonly record struct Spread(decimal Z, bool Stable)
{
    public static Spread Measure(List<decimal> levels, EthBtcPairsConfig config)
    {
        decimal mean = levels.Average();
        decimal deviations = 0m, path = 0m, energy = 0m, recent = 0m;
        for (int i = 0; i < levels.Count; i++)
        {
            decimal deviation = levels[i] - mean;
            deviations += deviation * deviation;
            if (i > 0)
            {
                decimal move = levels[i] - levels[i - 1];
                path += Math.Abs(move);
                energy += move * move;
                if (i >= levels.Count - config.FastBars)
                {
                    recent += move * move;
                }
            }
        }

        decimal variance = deviations / levels.Count;
        if (variance == 0m || energy == 0m)
        {
            return new Spread(0m, false);
        }

        // Compare squared RMS returns to avoid taking two more square roots.
        bool quiet = recent / config.FastBars <= config.MaxVolRatio * config.MaxVolRatio * energy / (levels.Count - 1);
        bool ranging = Math.Abs(levels[^1] - levels[0]) <= config.MaxEfficiency * path;
        bool turning = (levels[^1] - mean) * (levels[^1] - levels[^2]) < 0m;
        return new Spread((levels[^1] - mean) / Sqrt(variance), quiet && ranging && turning);
    }

    // Reduce to [1, 2) so |u| <= 1/3 in ln(x) = 2 (u + u^3/3 + u^5/5 + ...).
    // Both functions remain decimal throughout, including the initial Newton estimate.
    public static decimal LogRatio(decimal eth, decimal btc)
    {
        const decimal Ln2 = 0.6931471805599453094172321215m;
        decimal x = eth / btc;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(x);
        int exponent = 0;
        while (x < 1m)
        {
            x *= 2m;
            exponent--;
        }

        while (x >= 2m)
        {
            x /= 2m;
            exponent++;
        }

        decimal u = (x - 1m) / (x + 1m);
        decimal power = u, sum = u;
        for (int n = 3; n <= 61; n += 2)
        {
            power *= u * u;
            decimal term = power / n;
            if (term == 0m)
            {
                break;
            }

            sum += term;
        }

        return exponent * Ln2 + 2m * sum;
    }

    private static decimal Sqrt(decimal value)
    {
        decimal x = Math.Max(1m, value);
        while (true)
        {
            decimal next = (x + value / x) / 2m;
            if (next >= x)
            {
                return x;
            }

            x = next;
        }
    }
}
