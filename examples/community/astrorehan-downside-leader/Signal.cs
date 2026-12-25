namespace Astrorehan.DownsideLeader;

public readonly record struct Pair(decimal A, decimal B);

public readonly record struct Vote(decimal? Score, bool Exit);

public readonly record struct Decision(Vote First, Vote Second)
{
    // The first market wins exact ties. A zero score can be eligible.
    public int? Winner => First.Score is null
        ? Second.Score is null ? null : 1
        : Second.Score is null || First.Score >= Second.Score ? 0 : 1;

    public bool Sell(int asset) => asset == 0 ? First.Exit : Second.Exit;
}

/// <summary>Use the last pair as today's close and the preceding observations as history.</summary>
public static class Signal
{
    public static Decision Evaluate(IReadOnlyList<Pair> days, string ranking = "downside")
    {
        int w = days.Count - 1;
        if (w < 10)
        {
            throw new ArgumentException("Need at least ten changes.", nameof(days));
        }

        decimal a = days[w].A / days[0].A;
        decimal b = days[w].B / days[0].B;
        if (ranking == "firstOnly")
        {
            return new(new(a > 1m ? a : null, a <= 1m), new(null, true));
        }
        bool riskOff = a * b <= 1m;
        if (a <= 1m || b <= 1m)
        {
            return new(new(null, a <= 1m || riskOff), new(null, b <= 1m || riskOff));
        }
        if (ranking == "first")
        {
            return new(new(a, false), new(null, false));
        }
        if (ranking == "momentum")
        {
            return new(new(a, false), new(b, false));
        }

        // Stable ordering keeps earlier observations first on a tie.
        var worst = Enumerable.Range(1, w)
            .Select(k => (X: days[k].A / days[k - 1].A - 1m,
                          Y: days[k].B / days[k - 1].B - 1m))
            .OrderBy(x => x.X + x.Y).Take(w / 5).ToArray();
        return new(new(worst.Sum(r => r.X), false), new(worst.Sum(r => r.Y), false));
    }
}
