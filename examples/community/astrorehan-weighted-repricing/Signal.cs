namespace Astrorehan.WeightedRepricing;

public enum Variant
{
    Standard,
    Simple,
    WeightedOnly,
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
        int n = days.Count - 1;
        if (n <= 0)
        {
            throw new ArgumentException("Supply at least two closes.", nameof(days));
        }
        var votes = new Vote[days[0].Length];
        for (int asset = 0; asset < votes.Length; asset++)
        {
            decimal sum = 0m, weighted = 0m, motion = 0m, energy = 0m;
            for (int i = 1; i <= n; i++)
            {
                decimal close = days[i][asset].Close;
                decimal change = close / days[i - 1][asset].Close - 1m;
                sum += close;
                weighted += Math.Abs(change) * close;
                motion += Math.Abs(change);
                energy += change * change;
            }
            decimal last = days[n][asset].Close;
            decimal gain = last / days[0][asset].Close - 1m;
            // Cross products also handle a constant series without dividing by zero.
            bool aboveMean = last * n > sum;
            bool aboveWeighted = last * motion > weighted;
            bool supported = variant switch
            {
                Variant.Simple => aboveMean,
                Variant.WeightedOnly => aboveWeighted,
                _ => aboveWeighted && weighted * n > sum * motion,
            };
            // Squaring preserves the ordering of strictly positive gain / root-sum-square movement.
            decimal score = supported && gain > 0m && energy > 0m ? gain * gain / energy : 0m;
            decimal limit = motion == 0m ? .5m : Math.Min(.5m, .005m * n / motion);
            votes[asset] = new Vote(score, !aboveMean, limit);
        }
        return votes;
    }
}
