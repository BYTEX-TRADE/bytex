namespace Sireadell.DrawdownFloor;

/// <summary>
/// The arithmetic of the strategy, with no engine in it: the best equity of a rolling window, the floor under it,
/// and how much of the coin to hold. Kept apart so that every figure in it can be checked by hand.
/// </summary>
/// <remarks>
/// This is constant proportion portfolio insurance (Black and Jones, 1987; Perold and Sharpe, 1988) with the floor
/// ratcheted to a share of the best equity seen (Estep and Kritzman's TIPP, 1988). The only change from the textbook
/// rule is that the best equity is the best of a rolling window rather than of all time, so one bad month does not
/// leave the account in cash for good.
/// </remarks>
public sealed class FloorRule
{
    private readonly LinkedList<(long At, decimal Equity)> _best = new();
    private readonly long _windowNanos;

    public FloorRule(decimal multiplier, decimal floorFraction, decimal maxExposure, decimal peakWindowDays)
    {
        if (multiplier <= 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(multiplier), multiplier, "The multiplier must be positive.");
        }

        if (floorFraction is <= 0m or >= 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(floorFraction), floorFraction, "The floor must be a share of equity between 0 and 1.");
        }

        if (maxExposure is <= 0m or > 1m)
        {
            throw new ArgumentOutOfRangeException(nameof(maxExposure), maxExposure, "A cash account can hold between 0 and 100 % of equity in the coin.");
        }

        if (peakWindowDays < 0m)
        {
            throw new ArgumentOutOfRangeException(nameof(peakWindowDays), peakWindowDays, "The window cannot be negative.");
        }

        Multiplier = multiplier;
        FloorFraction = floorFraction;
        MaxExposure = maxExposure;
        _windowNanos = (long)(peakWindowDays * 86_400_000_000_000m);
    }

    public decimal Multiplier { get; }

    public decimal FloorFraction { get; }

    public decimal MaxExposure { get; }

    /// <summary>The best equity still inside the window, or zero before the first update.</summary>
    public decimal Peak => _best.First?.Value.Equity ?? 0m;

    /// <summary>The equity the rule will not knowingly risk going under.</summary>
    public decimal Floor => FloorFraction * Peak;

    /// <summary>Records the equity at a bar close and forgets what has left the window.</summary>
    public void Update(long at, decimal equity)
    {
        // A monotonic queue: every entry is larger than the one behind it, so the front is the window's best.
        while (_best.Last is { } last && last.Value.Equity <= equity)
        {
            _best.RemoveLast();
        }

        _best.AddLast((at, equity));
        if (_windowNanos > 0)
        {
            while (_best.First is { } first && first.Value.At < at - _windowNanos)
            {
                _best.RemoveFirst();
            }
        }
    }

    /// <summary>What to hold in the coin, in quote currency: the multiplier times the cushion, never below zero and never above the cap.</summary>
    public decimal Target(decimal equity)
    {
        decimal cushion = equity - Floor;
        return cushion <= 0m ? 0m : Math.Min(Multiplier * cushion, MaxExposure * equity);
    }

    /// <summary>
    /// The price at which the account would be worth exactly the floor, holding <paramref name="coin"/> of the coin and
    /// <paramref name="cash"/> in quote currency; null when no fall of the price can take it there.
    /// </summary>
    public decimal? FloorPrice(decimal cash, decimal coin)
    {
        if (coin <= 0m)
        {
            return null;
        }

        decimal price = (Floor - cash) / coin;
        return price > 0m ? price : null;
    }

    /// <summary>The state worth keeping across a restart: the window's candidates for best equity.</summary>
    public IReadOnlyList<(long At, decimal Equity)> Snapshot() => [.. _best];

    public void Restore(IEnumerable<(long At, decimal Equity)> entries)
    {
        _best.Clear();
        foreach ((long at, decimal equity) in entries)
        {
            Update(at, equity);
        }
    }
}
