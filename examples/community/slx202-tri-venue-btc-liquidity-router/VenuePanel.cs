namespace Slx202.TriVenue;

/// <summary>One UTC observation contains all three closes. Statistics use completed prior panels only.</summary>
internal sealed class VenuePanel
{
    internal const int Period = 42;

    private readonly Queue<Frame> _past = new();
    private readonly decimal[] _maker;

    internal VenuePanel(decimal[] maker) => _maker = maker;

    internal bool Ready => _past.Count == Period;

    internal void Record(decimal[] prices)
    {
        _past.Enqueue(new Frame((decimal[])prices.Clone()));
        if (_past.Count > Period)
        {
            _past.Dequeue();
        }
    }

    internal decimal Anchor => Median(_past.Select(p => p.Mid));

    // A common padding proportional to recent absolute moves of the cross-venue median.
    internal decimal Cushion()
    {
        decimal[] values = _past.Select(p => p.Mid).ToArray();
        decimal absoluteMove = Median(values.Skip(1).Select((v, i) => Math.Abs(v / values[i] - 1m)));
        return Math.Clamp(absoluteMove / 10m, 0.0002m, 0.0008m);
    }

    internal decimal Surprise(Frame current, int bid, int ask)
    {
        decimal Net(Frame p) =>
            10000m * (p.Price[ask] * (1m - _maker[ask]) - p.Price[bid] * (1m + _maker[bid])) / p.Mid;

        decimal mean = _past.Average(Net);
        decimal variance = _past.Sum(p =>
        {
            decimal deviation = Net(p) - mean;
            return deviation * deviation;
        }) / (Period - 1);
        decimal sigma = Math.Max(0.75m, (decimal)Math.Sqrt((double)variance));
        return (Net(current) - mean) / sigma;
    }

    private static decimal Median(IEnumerable<decimal> values)
    {
        decimal[] x = values.Order().ToArray();
        return (x[(x.Length - 1) / 2] + x[x.Length / 2]) / 2m;
    }

    internal readonly record struct Frame(decimal[] Price)
    {
        internal decimal Mid { get; } = Median(Price);
    }
}
