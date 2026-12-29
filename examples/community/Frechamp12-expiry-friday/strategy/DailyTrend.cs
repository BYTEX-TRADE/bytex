namespace Bytex.Community.ExpiryFriday;

/// <summary>
/// Is the last daily close above the average of the last N daily closes? Days end at 00:00 UTC. The answer changes once
/// a day at most, and is unknown until N days have closed.
/// </summary>
public sealed class DailyTrend
{
    private readonly int _days;
    private readonly Queue<decimal> _closes = new();
    private DateOnly? _day;
    private decimal _last;
    private decimal _sum;

    public DailyTrend(int days)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(days, 1);
        _days = days;
    }

    /// <summary>True, false, or null while there are too few days to say.</summary>
    public bool? IsUp { get; private set; }

    /// <summary>Takes one intraday close. <paramref name="closeTime"/> is when the candle ended.</summary>
    public void Update(DateTimeOffset closeTime, decimal close)
    {
        // A candle that ends at midnight is the last one of the day before.
        DateOnly day = DateOnly.FromDateTime(closeTime.UtcDateTime.AddTicks(-1));
        if (_day is { } previous && day > previous)
        {
            // The archive has gaps. When a day's midnight candle is missing, its last known close stands.
            CloseDay();
        }

        _last = close;
        _day = day;
        if (closeTime.UtcDateTime.TimeOfDay == TimeSpan.Zero)
        {
            CloseDay();
            _day = null;
        }
    }

    private void CloseDay()
    {
        _closes.Enqueue(_last);
        _sum += _last;
        if (_closes.Count > _days)
        {
            _sum -= _closes.Dequeue();
        }

        IsUp = _closes.Count == _days ? _last > _sum / _days : null;
    }
}
