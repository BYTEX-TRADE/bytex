namespace Astrorehan.DualClearance;

public enum Variant
{
    Standard,
    Positive,
    Unrestricted,
}

public readonly record struct Observation(decimal Close);
public readonly record struct Vote(decimal Score, bool Exit, decimal Limit);

/// <summary>Prices are ordered from oldest to newest. The first instrument wins a positive tie.</summary>
public static class Signal
{
    public static int Winner(IReadOnlyList<Vote> votes)
    {
        int best = -1;
        for (int i = 0; i < votes.Count; i++)
        {
            if (votes[i].Score > 0m && (best < 0 || votes[i].Score > votes[best].Score))
            {
                best = i;
            }
        }
        return best;
    }

    public static Vote[] Evaluate(IReadOnlyList<Observation[]> days, Variant variant = Variant.Standard)
    {
        if (days.Count < 2 || days[0].Length < 3)
        {
            throw new ArgumentException("Supply two guards and a separate reserve, with at least two closes.", nameof(days));
        }
        var votes = new Vote[days[0].Length];
        bool cleared = true;
        for (int asset = 0; asset < votes.Length; asset++)
        {
            decimal high = days[0][asset].Close;
            decimal worst = 0m, energy = 0m, downside = 0m;
            for (int i = 1; i < days.Count; i++)
            {
                decimal close = days[i][asset].Close;
                decimal change = close / days[i - 1][asset].Close - 1m;
                energy += change * change;
                if (change < 0m)
                {
                    downside += change * change;
                }
                high = Math.Max(high, close);
                worst = Math.Max(worst, (high - close) / high);
            }
            decimal gain = days[^1][asset].Close / days[0][asset].Close - 1m;
            // Compare twice the positive gain with the root sum of squared losses.
            if (asset < 2)
            {
                cleared &= gain > 0m && (variant == Variant.Positive || 4m * gain * gain > downside);
            }
            decimal score = gain > 0m && energy > 0m ? gain * gain / energy : 0m;
            decimal limit = worst == 0m ? .5m : Math.Min(.5m, .05m / worst);
            votes[asset] = new Vote(score, gain <= 0m, limit);
        }

        if (variant != Variant.Unrestricted)
        {
            for (int i = 0; i < votes.Length; i++)
            {
                bool reserve = i == votes.Length - 1;
                if (reserve == cleared)
                {
                    votes[i] = new Vote(0m, true, 0m);
                }
            }
        }
        return votes;
    }
}
