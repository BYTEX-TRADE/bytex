#:project VolumePivot.csproj
#:property PublishAot=false

using Astrorehan.VolumePivot;

// All 42 candles close at 100. The first 21 volumes are 10 and the other
// 21 are 20 or higher, so the exact median is 15.
foreach (int direction in new[] { -1, 1 })
{
    decimal close = 100 + direction;
    if (Warm(3).Observe(101, 99, close, 15.1m) != (direction, 2m))
    {
        throw new InvalidOperationException("A three-bar-old pivot must allow a strict cross.");
    }
    if (Warm(3).Observe(101, 99, close, 15m).Side != 0 ||
        Warm(2).Observe(101, 99, close, 50m).Side != 0 ||
        Warm(3).Observe(101, 99, 100, 50m).Side != 0)
    {
        throw new InvalidOperationException("Median volume, a young pivot or a touch must not qualify.");
    }
}

// A record-volume candle with midpoint 104.5 must still be judged against
// the old pivot at 100. The last 18 true ranges are 16 × 2, 4 and 8.
var window = Warm(5, tie: true);
var gap = window.Observe(108, 101, 102, 1000);
if (gap.Side != 1 || gap.MeanRange != 44m / 18m)
{
    throw new InvalidOperationException("The oldest tied maximum must win and the price gap must count.");
}
if (window.Observe(108, 100, 100, 50).Side != 0)
{
    throw new InvalidOperationException("The new volume record is only one bar old.");
}

static PivotWindow Warm(int age, bool tie = false)
{
    PivotWindow window = new();
    for (int i = 0; i < 42; i++)
    {
        bool younger = tie && i == 41;
        decimal volume = i == 42 - age || younger ? 40 : i < 21 ? 10 : 20;
        if (window.Observe(younger ? 103 : 101, 99, 100, volume).Side != 0)
        {
            throw new InvalidOperationException("Cannot trade before a full week of history.");
        }
    }
    return window;
}
