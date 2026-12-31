namespace TakerFlowRotation;

/// <summary>One coin on a rebalance day: how much it trades and which way its aggressive flow leans.</summary>
public readonly record struct Candidate(string Symbol, decimal AverageVolume, decimal Score);

/// <summary>Which coins to hold. Pure functions, so that they can be checked by hand.</summary>
public static class Ranking
{
    /// <summary>The most traded coins, largest first. Ties go by symbol so that a run always repeats.</summary>
    public static IReadOnlyList<Candidate> MostTraded(IEnumerable<Candidate> candidates, int count) =>
        [.. candidates.OrderByDescending(c => c.AverageVolume).ThenBy(c => c.Symbol, StringComparer.Ordinal).Take(count)];

    /// <summary>The coins with the strongest aggressive buying to hold long, and with the weakest to hold short.</summary>
    public static (IReadOnlyList<Candidate> Longs, IReadOnlyList<Candidate> Shorts) Split(IReadOnlyList<Candidate> universe, int perSide)
    {
        ArgumentNullException.ThrowIfNull(universe);
        if (universe.Count < 2 * perSide)
        {
            return ([], []);
        }

        List<Candidate> ranked = [.. universe.OrderByDescending(c => c.Score).ThenBy(c => c.Symbol, StringComparer.Ordinal)];
        return (ranked[..perSide], ranked[^perSide..]);
    }

    /// <summary>
    /// The placebo: the same scores dealt out to the same coins at random. The generator is written out here because
    /// the sequence of <see cref="Random"/> is not promised to stay the same between .NET versions.
    /// </summary>
    public static IReadOnlyList<Candidate> Shuffle(IReadOnlyList<Candidate> universe, int seed, long day)
    {
        ArgumentNullException.ThrowIfNull(universe);
        decimal[] scores = [.. universe.Select(c => c.Score)];
        ulong state = unchecked(((ulong)seed * 0x9E3779B97F4A7C15UL) ^ (ulong)day);
        for (int i = scores.Length - 1; i > 0; i--)
        {
            state = unchecked(state + 0x9E3779B97F4A7C15UL);
            ulong z = state;
            z = unchecked((z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL);
            z = unchecked((z ^ (z >> 27)) * 0x94D049BB133111EBUL);
            int j = (int)((z ^ (z >> 31)) % (ulong)(i + 1));
            (scores[i], scores[j]) = (scores[j], scores[i]);
        }

        return [.. universe.Select((c, i) => c with { Score = scores[i] })];
    }
}
