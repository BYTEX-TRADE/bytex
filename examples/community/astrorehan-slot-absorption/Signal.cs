namespace Astrorehan.SlotAbsorption;

public sealed class Signal
{
    private readonly Queue<(decimal Volume, decimal Range)>[] _slots =
        Enumerable.Range(0, 6).Select(_ => new Queue<(decimal, decimal)>()).ToArray();
    private (decimal High, decimal Low, DateTimeOffset Until)? _box;

    public (int Direction, decimal Stop, DateTimeOffset Expiry)? Update(
        DateTimeOffset time, decimal high, decimal low, decimal close, decimal volume)
    {
        var history = _slots[time.Hour / 4];
        decimal range = high - low;
        bool absorbed = false;
        if (history.Count == 15)
        {
            // Compare like hours, excluding the observation being classified.
            decimal normalVolume = history.Select(x => x.Volume).Order().ElementAt(7);
            decimal normalRange = history.Select(x => x.Range).Order().ElementAt(7);
            absorbed = normalVolume > 0m && volume >= 1.5m * normalVolume && range > 0m && range <= normalRange;
            history.Dequeue();
        }
        history.Enqueue((volume, range));

        if (_box is { } box && time <= box.Until)
        {
            if (close > box.High || close < box.Low)
            {
                _box = null;
                return close > box.High ? (1, box.Low, time.AddHours(24)) : (-1, box.High, time.AddHours(24));
            }
            if (time < box.Until)
            {
                return null;
            }
        }

        _box = absorbed ? (high, low, time.AddHours(8)) : null;
        return null;
    }
}
