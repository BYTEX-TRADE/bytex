namespace Sireadell.ThreeTimesHindsight.Tool;

/// <summary>
/// The other side of the promise: the cheapest any on/off schedule could have been, chosen with the whole history known.
/// Written apart from the strategy, so the check does not lean on the code it checks.
/// </summary>
public static class Hindsight
{
    /// <summary>The cost of the best schedule for every beginning of the history, starting off and paying <paramref name="fee"/> per switch.</summary>
    public static decimal[] Best(IReadOnlyList<decimal> rates, decimal fee)
    {
        ArgumentNullException.ThrowIfNull(rates);
        decimal[] best = new decimal[rates.Count];
        decimal off = 0m;
        decimal on = fee;
        for (int i = 0; i < rates.Count; i++)
        {
            decimal fromOff = Math.Min(off, on + fee);
            decimal fromOn = Math.Min(on, off + fee);
            off = fromOff + Math.Max(rates[i], 0m);
            on = fromOn + Math.Max(-rates[i], 0m);
            best[i] = Math.Min(off, on);
        }

        return best;
    }

    /// <summary>What a given schedule cost. <paramref name="on"/> is the state each payment met.</summary>
    public static decimal Cost(IReadOnlyList<decimal> rates, IReadOnlyList<bool> on, decimal fee, int shift = 0)
    {
        ArgumentNullException.ThrowIfNull(rates);
        ArgumentNullException.ThrowIfNull(on);
        decimal cost = 0m;
        bool before = false;
        for (int i = 0; i < rates.Count; i++)
        {
            bool now = on[(i + shift) % on.Count];
            cost += (now ? Math.Max(-rates[i], 0m) : Math.Max(rates[i], 0m)) + (now == before ? 0m : fee);
            before = now;
        }

        return cost;
    }
}
