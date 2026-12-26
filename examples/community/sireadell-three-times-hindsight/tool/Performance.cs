namespace Sireadell.ThreeTimesHindsight.Tool;

/// <summary>What an equity series returned, and the most it fell from an earlier best, both in percent.</summary>
public sealed record Performance(decimal ReturnPercent, decimal DrawdownPercent)
{
    /// <summary>Return divided by maximum drawdown, the figure of the marks. Null when there was no drawdown to divide by.</summary>
    public decimal? Ratio => DrawdownPercent > 0m ? ReturnPercent / DrawdownPercent : null;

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

        return new Performance(100m * ((last / start) - 1m), 100m * worst);
    }

    /// <summary>
    /// True when this one's figure is above the other's. A run that lost money beats nothing: below zero, a deeper
    /// fall would make the figure look better. An account that never fell has no figure and wins nothing either.
    /// </summary>
    public bool Beats(Performance other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return ReturnPercent > 0m && Ratio is { } mine && other.Ratio is { } theirs && mine > theirs;
    }
}
