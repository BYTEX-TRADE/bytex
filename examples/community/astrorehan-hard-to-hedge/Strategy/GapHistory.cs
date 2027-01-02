namespace Astrorehan.HardToHedge;

/// <summary>The gaps of the last minutes, kept both in order of time and sorted, so that the median is always at hand.</summary>
internal sealed class GapHistory(int minutes, int needed)
{
    private readonly Queue<(long Minute, double Gap)> _byTime = new(minutes + 1);
    private readonly List<double> _sorted = new(minutes + 1);

    public void Add(long minute, double gap)
    {
        _byTime.Enqueue((minute, gap));
        int at = _sorted.BinarySearch(gap);
        _sorted.Insert(at < 0 ? ~at : at, gap);
    }

    /// <summary>The median gap of the minutes before this one, or nothing when too few are known.</summary>
    public double? MedianBefore(long minute)
    {
        while (_byTime.TryPeek(out (long Minute, double Gap) oldest) && oldest.Minute < minute - minutes)
        {
            _sorted.RemoveAt(_sorted.BinarySearch(_byTime.Dequeue().Gap));
        }

        int n = _sorted.Count;
        return n < needed ? null : (_sorted[(n - 1) / 2] + _sorted[n / 2]) / 2d;
    }
}
