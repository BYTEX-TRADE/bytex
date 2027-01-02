namespace Sireadell.ShuffleTest;

/// <summary>What one test of one window measured.</summary>
/// <param name="Actual">The biggest fall from a running high in the order that was judged, in log terms.</param>
/// <param name="Room">The fall that <c>stopQuantile</c> of the shuffled orders stayed within, in log terms.</param>
/// <param name="AtOrBelow">How many shuffled orders fell no further than <paramref name="Actual"/>. Ties count.</param>
/// <param name="Shuffles">How many shuffled orders were drawn.</param>
public readonly record struct ShuffleReading(double Actual, double Room, int AtOrBelow, int Shuffles)
{
    /// <summary>The usual permutation p value: the real order counts as one of the orders.</summary>
    public decimal PassShare => (1m + AtOrBelow) / (1m + Shuffles);

    /// <summary>Compared as whole orders, so that 50 of 1,000 is exactly 0.05 and passes.</summary>
    public bool Passes(decimal passLevel) => 1m + AtOrBelow <= passLevel * (1m + Shuffles);
}

/// <summary>
/// The whole rule, with no Engine types in it. It shuffles the returns of a window and asks how many of the shuffled
/// orders had as small a worst fall as the order that really happened.
/// </summary>
public static class ShuffleRule
{
    /// <summary>Sums of the same numbers in another order differ in the last bits. This is far above that, far below a tick.</summary>
    private const double Tie = 1e-12;

    /// <summary>Log returns between consecutive closes: one fewer than there are closes.</summary>
    public static double[] LogReturns(IReadOnlyList<decimal> closes)
    {
        ArgumentNullException.ThrowIfNull(closes);
        double[] returns = new double[Math.Max(0, closes.Count - 1)];
        for (int i = 0; i < returns.Length; i++)
        {
            returns[i] = Math.Log((double)(closes[i + 1] / closes[i]));
        }

        return returns;
    }

    /// <summary>The biggest fall from a running high while walking the returns in the order given. The start counts as a high.</summary>
    public static double MaxDrop(ReadOnlySpan<double> returns)
    {
        double level = 0d;
        double peak = 0d;
        double worst = 0d;
        foreach (double step in returns)
        {
            level += step;
            peak = Math.Max(peak, level);
            worst = Math.Max(worst, peak - level);
        }

        return worst;
    }

    /// <summary>
    /// Shuffles the returns <paramref name="shuffles"/> times. With <paramref name="placebo"/> the order that is judged
    /// is one more shuffle, drawn after the others, so the room is the same with and without it.
    /// </summary>
    public static ShuffleReading Read(ReadOnlySpan<double> returns, int shuffles, decimal stopQuantile, ulong seed, bool placebo = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(shuffles, 1);
        if (stopQuantile is <= 0m or > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(stopQuantile), stopQuantile, "The stop quantile lies above 0 and at or below 1.");
        }

        SplitMix64 random = new(seed);
        double[] copy = new double[returns.Length];
        double[] drops = new double[shuffles];
        for (int k = 0; k < shuffles; k++)
        {
            returns.CopyTo(copy);
            random.Shuffle(copy);
            drops[k] = MaxDrop(copy);
        }

        double actual;
        if (placebo)
        {
            returns.CopyTo(copy);
            random.Shuffle(copy);
            actual = MaxDrop(copy);
        }
        else
        {
            actual = MaxDrop(returns);
        }

        int atOrBelow = 0;
        foreach (double drop in drops)
        {
            if (drop <= actual + Tie)
            {
                atOrBelow++;
            }
        }

        Array.Sort(drops);
        int rank = (int)Math.Ceiling(stopQuantile * shuffles);
        return new ShuffleReading(actual, drops[rank - 1], atOrBelow, shuffles);
    }

    /// <summary>Each bar has its own shuffles, fixed by the seed and the bar's close time, whatever ran before it.</summary>
    public static ulong SeedFor(long seed, long closeTimeNanoseconds) => unchecked((ulong)(seed ^ closeTimeNanoseconds));

    /// <summary>The share of the price that a fall of <paramref name="room"/> in log terms takes away.</summary>
    public static decimal DropFraction(double room) => 1m - (decimal)Math.Exp(-room);

    /// <summary>
    /// The size at which a fall of <paramref name="room"/> from <paramref name="close"/> costs
    /// <paramref name="riskFraction"/> of equity, held under <paramref name="maxExposure"/> of equity. Not yet rounded
    /// to a lot.
    /// </summary>
    public static decimal Size(decimal equity, decimal close, double room, decimal riskFraction, decimal maxExposure)
    {
        decimal drop = DropFraction(room);
        if (equity <= 0m || close <= 0m || drop <= 0m)
        {
            return 0m;
        }

        return Math.Min(equity * riskFraction / (close * drop), equity * maxExposure / close);
    }
}

/// <summary>The stop: a fixed distance under the highest close since the signal. It can only rise.</summary>
public sealed class StopTrail
{
    public StopTrail(double room, decimal peakClose, int barsHeld = 0)
    {
        if (!(room > 0d) || !double.IsFinite(room))
        {
            throw new ArgumentOutOfRangeException(nameof(room), room, "The room must be a positive number.");
        }

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(peakClose);
        ArgumentOutOfRangeException.ThrowIfNegative(barsHeld);
        Room = room;
        PeakClose = peakClose;
        BarsHeld = barsHeld;
    }

    /// <summary>The fall allowed from the highest close, in log terms. Fixed at the signal.</summary>
    public double Room { get; }

    public decimal PeakClose { get; private set; }

    public int BarsHeld { get; private set; }

    public decimal Level => PeakClose * (1m - ShuffleRule.DropFraction(Room));

    public void OnClose(decimal close)
    {
        BarsHeld++;
        PeakClose = Math.Max(PeakClose, close);
    }
}

/// <summary>
/// SplitMix64 (Steele, Lea and Flood, 2014), written out so that a shuffle is the same on every machine and every
/// runtime version.
/// </summary>
public struct SplitMix64(ulong seed)
{
    private ulong _state = seed;

    public ulong Next()
    {
        unchecked
        {
            _state += 0x9E3779B97F4A7C15UL;
            ulong z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            return z ^ (z >> 31);
        }
    }

    /// <summary>A whole number from 0 up to but not including <paramref name="bound"/>, each equally likely.</summary>
    public int Below(int bound)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(bound, 1);
        ulong n = (ulong)bound;

        // 2^64 is not a multiple of most bounds. Draws from the uneven first part are thrown away.
        ulong uneven = unchecked(0UL - n) % n;
        ulong draw;
        do
        {
            draw = Next();
        }
        while (draw < uneven);

        return (int)(draw % n);
    }

    /// <summary>Fisher-Yates: every order of the values is equally likely.</summary>
    public void Shuffle(Span<double> values)
    {
        for (int i = values.Length - 1; i > 0; i--)
        {
            int j = Below(i + 1);
            (values[i], values[j]) = (values[j], values[i]);
        }
    }
}
