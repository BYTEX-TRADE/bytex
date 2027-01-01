namespace SegregatedCarry;

/// <summary>The risk rules as pure functions of decimals.</summary>
public static class RiskEngine
{
    /// <summary>Grossman-Zhou: 1 at the peak, 0 once equity is <paramref name="drawdownLimit"/> below it.</summary>
    public static decimal GrossmanZhou(decimal equity, decimal peak, decimal drawdownLimit) =>
        peak <= 0m ? 0m : Math.Clamp(decimal.Round((equity - ((1m - drawdownLimit) * peak)) / (drawdownLimit * peak), 12), 0m, 1m);

    /// <summary>Largest gross notional whose CVaR99 (per unit notional) stays within limit * equity.</summary>
    public static decimal BasisCap(decimal equity, decimal limit, decimal unitCvar) =>
        unitCvar <= 0m ? decimal.MaxValue : limit * equity / unitCvar;

    /// <summary>Perp wallet buffer: (equity - maintenance) / notional.</summary>
    public static decimal Buffer(decimal walletEquity, decimal maintenance, decimal notional) =>
        notional <= 0m ? decimal.MaxValue : (walletEquity - maintenance) / notional;

    /// <summary>
    /// Fraction f of every held pair to close so the buffer comes back to <paramref name="restore"/>:
    /// equity - f*N*fee - (1-f)*M = restore*(1-f)*N, hence f = (N*(restore + M/N) - equity) / (N*(restore + M/N - fee)).
    /// </summary>
    public static decimal LarTrimFraction(decimal walletEquity, decimal maintenance, decimal notional, decimal restore, decimal feeRate)
    {
        if (notional <= 0m)
        {
            return 0m;
        }

        decimal need = (restore * notional) + maintenance;
        decimal denominator = need - (notional * feeRate);
        return need <= walletEquity ? 0m : denominator <= 0m ? 1m : Math.Clamp((need - walletEquity) / denominator, 0m, 1m);
    }

    /// <summary>Portfolio weights over the selected assets: equal, or carry per unit of its own CVaR (floored).</summary>
    public static decimal[] Weights(IReadOnlyList<decimal> carry, IReadOnlyList<decimal> cvar, bool equal, decimal cvarFloor = 0.0001m)
    {
        int n = carry.Count;
        decimal[] score = new decimal[n];
        for (int i = 0; i < n; i++)
        {
            score[i] = equal ? 1m : Math.Max(carry[i], 0m) / Math.Max(cvar[i], cvarFloor);
        }

        decimal total = score.Sum();
        return score.Select(s => total > 0m ? s / total : 1m / n).ToArray();
    }

    /// <summary>Rounds a base quantity onto the lattice.</summary>
    public static decimal Lattice(decimal quantity, decimal step, bool up) =>
        (up ? decimal.Ceiling(quantity / step) : decimal.Floor(quantity / step)) * step;
}
