namespace Astrorehan.VolumeAcceptance;

public enum Variant
{
    Standard,
    EqualDays,
    Uncapped,
    PriceOnly,
}

public readonly record struct Observation(decimal Close, decimal Turnover = 0m);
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
        if (n < 4)
        {
            throw new ArgumentException("The recent quarter requires at least one day.", nameof(days));
        }

        int boundary = n - n / 4;
        var votes = new Vote[days[0].Length];
        for (int asset = 0; asset < votes.Length; asset++)
        {
            decimal high = days[1][asset].Close, low = high;
            decimal accepted = 0m, total = 0m, motion = 0m;
            for (int i = 1; i <= n; i++)
            {
                var day = days[i][asset];
                motion += Math.Abs(day.Close / days[i - 1][asset].Close - 1m);
                if (i <= boundary)
                {
                    high = Math.Max(high, day.Close);
                    low = Math.Min(low, day.Close);
                    continue;
                }
                decimal weight = variant == Variant.EqualDays ? 1m : day.Turnover;
                total += weight;
                if (day.Close > high)
                {
                    accepted += weight;
                }
            }

            decimal last = days[^1][asset].Close;
            decimal excess = last / high - 1m;
            decimal limit = motion == 0m ? .5m : Math.Min(.5m, .005m * n / motion);
            decimal score = 0m;
            if (excess > 0m && (variant == Variant.Uncapped || excess < Math.Max(.02m, 3m * motion / n)))
            {
                // PriceOnly keeps the distance test but discards the turnover requirement.
                score = variant == Variant.PriceOnly ? excess : 2m * accepted > total ? accepted / total : 0m;
            }
            votes[asset] = new Vote(score, 2m * last <= high + low, limit);
        }
        return votes;
    }
}
