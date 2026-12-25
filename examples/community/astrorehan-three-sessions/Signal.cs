namespace Astrorehan.ThreeSessions;

public readonly record struct Sessions(decimal First, decimal Second, decimal Third);

public readonly record struct Observation(decimal Close, Sessions? Moves = null);

public readonly record struct Pair(Observation A, Observation B)
{
    public Observation this[int index] => index == 0 ? A : B;
}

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
    public static Decision Evaluate(IReadOnlyList<Pair> days, bool control = false)
    {
        int w = days.Count - 1;
        if (w < 10)
        {
            throw new ArgumentException("Need at least ten changes.", nameof(days));
        }

        decimal a = days[w].A.Close / days[0].A.Close;
        decimal b = days[w].B.Close / days[0].B.Close;
        if (control)
        {
            return new(new(a > 1m ? a : null, a <= 1m), new(b > 1m ? b : null, b <= 1m));
        }
        return new(Score(days, 0), Score(days, 1));
    }

    private static Vote Score(IReadOnlyList<Pair> days, int asset)
    {
        decimal x = 0m, y = 0m, z = 0m;
        for (int j = 1; j < days.Count; j++)
        {
            if (days[j][asset].Moves is { } moves)
            {
                x += moves.First;
                y += moves.Second;
                z += moves.Third;
            }
        }

        int positive = (x > 0m ? 1 : 0) + (y > 0m ? 1 : 0) + (z > 0m ? 1 : 0);
        return new(positive == 3 ? Math.Min(x, Math.Min(y, z)) : null, positive < 2);
    }
}
