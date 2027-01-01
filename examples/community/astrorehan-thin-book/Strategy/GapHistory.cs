namespace Astrorehan.ThinBook;

/// <summary>The gaps of the last minutes, kept both in order of time and sorted, so that the median is always at hand.</summary>
internal sealed class GapHistory(int length, int needed)
{
    private readonly Queue<(long Minute, double Gap)> _byTime = new(length + 1);
    private readonly List<double> _sorted = new(length + 1);

    public void Add(long minute, double gap)
    {
        _byTime.Enqueue((minute, gap));
        int at = _sorted.BinarySearch(gap);
        _sorted.Insert(at < 0 ? ~at : at, gap);
        if (_byTime.Count > length)
        {
            _sorted.RemoveAt(_sorted.BinarySearch(_byTime.Dequeue().Gap));
        }
    }

    /// <summary>Nothing when too few minutes are known, or when they reach back more than one and a half times the length.</summary>
    public double? Median(long minute)
    {
        int n = _sorted.Count;
        if (n < needed || minute - _byTime.Peek().Minute > length * 3L / 2)
        {
            return null;
        }

        return (_sorted[(n - 1) / 2] + _sorted[n / 2]) / 2d;
    }
}
