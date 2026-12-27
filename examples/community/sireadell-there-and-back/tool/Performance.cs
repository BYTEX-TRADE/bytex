namespace Sireadell.ThereAndBack.Tool;

/// <summary>What an equity series ended at as a multiple of its start, and the most it fell from an earlier best, as a share.</summary>
public sealed record Performance(decimal Multiple, decimal Drawdown)
{
    public decimal ReturnPercent => 100m * (Multiple - 1m);

    public decimal DrawdownPercent => 100m * Drawdown;

    /// <summary>The logarithm of the multiple divided by the maximum drawdown.</summary>
    public double Ratio => Drawdown == 0m ? 0 : Math.Log((double)Multiple) / (double)Drawdown;

    public static Performance Of(decimal start, IEnumerable<decimal> equity)
    {
        ArgumentNullException.ThrowIfNull(equity);
        decimal best = start;
        decimal last = start;
        decimal worst = 0m;
        foreach (decimal value in equity)
        {
            best = Math.Max(best, value);
            worst = Math.Max(worst, (best - value) / best);
            last = value;
        }

        return new Performance(last / start, worst);
    }

    /// <summary>
    /// Better for the fall it took. Below zero a deeper fall would make the ratio look better, so when both lost money the
    /// one that lost less is better, and one that made money beats one that did not.
    /// </summary>
    public bool Beats(Performance other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Multiple <= 1m && other.Multiple <= 1m ? Multiple > other.Multiple : Ratio > other.Ratio;
    }
}
