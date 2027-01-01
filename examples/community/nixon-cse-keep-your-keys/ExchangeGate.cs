namespace KeepYourKeys;

/// <summary>How much one exchange may hold, as a share of all the money. This is the strategy's main risk rule.</summary>
public sealed class ExchangeGate(decimal firstSlice, decimal largestSlice)
{
    private decimal _largestReturned;

    /// <summary>True after a slice came home late. A stopped exchange gets nothing more until it pays.</summary>
    public bool IsStopped { get; private set; }

    public bool HasPaid => _largestReturned > 0m;

    /// <summary>The next slice: the first size, then twice the largest that came home, never above the cap.</summary>
    public decimal Limit => IsStopped ? 0m : Math.Min(largestSlice, Math.Max(firstSlice, 2m * _largestReturned));

    /// <summary>Trust does not carry over from one swap to the next.</summary>
    public void StartSwap() => _largestReturned = 0m;

    public void SliceReturned(decimal share)
    {
        // An exchange that was late and has now paid starts again from the first size.
        _largestReturned = IsStopped ? 0m : Math.Max(_largestReturned, share);
        IsStopped = false;
    }

    public void SliceIsLate()
    {
        IsStopped = true;
        _largestReturned = 0m;
    }
}
