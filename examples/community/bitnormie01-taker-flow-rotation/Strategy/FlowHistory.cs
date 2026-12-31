namespace TakerFlowRotation;

/// <summary>
/// The last days of aggressive buying and aggressive selling in one coin, in USDT. A day is only ever added when its
/// candle has closed, and a day that is missing stays missing: nothing is filled in.
/// </summary>
public sealed class FlowHistory
{
    private readonly long[] _buyDay;
    private readonly long[] _sellDay;
    private readonly decimal[] _buy;
    private readonly decimal[] _sell;

    public FlowHistory(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _buyDay = new long[capacity];
        _sellDay = new long[capacity];
        _buy = new decimal[capacity];
        _sell = new decimal[capacity];
        Array.Fill(_buyDay, -1L);
        Array.Fill(_sellDay, -1L);
    }

    public void AddBuying(long day, decimal quoteVolume)
    {
        _buyDay[day % _buyDay.Length] = day;
        _buy[day % _buy.Length] = quoteVolume;
    }

    public void AddSelling(long day, decimal quoteVolume)
    {
        _sellDay[day % _sellDay.Length] = day;
        _sell[day % _sell.Length] = quoteVolume;
    }

    /// <summary>Whether the coin really traded on that day.</summary>
    public bool Traded(long day) => day >= 0 && Volume(day) > 0m;

    /// <summary>Average daily volume over the days ending with this one, or null when any of them is missing.</summary>
    public decimal? AverageVolume(long lastDay, int days)
    {
        decimal total = 0m;
        for (long day = lastDay - days + 1; day <= lastDay; day++)
        {
            if (!Traded(day))
            {
                return null;
            }

            total += Volume(day);
        }

        return total / days;
    }

    /// <summary>
    /// Average over the days ending with this one of the share of volume bought aggressively, less a half: above zero
    /// the buyers crossed the spread more often than the sellers. Null when any day is missing.
    /// </summary>
    public decimal? Imbalance(long lastDay, int days)
    {
        decimal total = 0m;
        for (long day = lastDay - days + 1; day <= lastDay; day++)
        {
            if (!Traded(day))
            {
                return null;
            }

            total += (_buy[day % _buy.Length] / Volume(day)) - 0.5m;
        }

        return total / days;
    }

    private decimal Volume(long day)
    {
        long slot = day % _buy.Length;
        return _buyDay[slot] == day && _sellDay[slot] == day ? _buy[slot] + _sell[slot] : 0m;
    }
}
