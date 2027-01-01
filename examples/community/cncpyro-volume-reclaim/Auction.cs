namespace VolumeReclaim;

internal readonly record struct Candle(decimal Low, decimal Close, decimal Volume);
internal readonly record struct Ticket(decimal Quantity, decimal Stop, decimal Ceiling);
internal readonly record struct View(decimal Fast, decimal Middle, decimal Slow, decimal Price, decimal Low)
{
    public bool Qualified => Price > Fast && Fast > Middle && Middle > Slow;
}

// The six-hour close is a proxy for the distribution of volume within a bar.
// This is a volume-weighted mean of closes, not trade-level VWAP.
internal sealed class Auction(int week = 28, bool weighted = true)
{
    private readonly Queue<Candle> _bars = new();

    public void Add(Candle bar)
    {
        if (bar.Low <= 0m || bar.Close < bar.Low || bar.Volume <= 0m)
        {
            throw new InvalidDataException("Invalid candle.");
        }

        _bars.Enqueue(bar);
        if (_bars.Count > week * 12)
        {
            _bars.Dequeue();
        }
    }

    public View? Observe()
    {
        if (_bars.Count != week * 12)
        {
            return null;
        }

        Candle[] bars = _bars.ToArray();
        decimal Mean(int width)
        {
            decimal numerator = 0m, denominator = 0m;
            for (int i = bars.Length - width; i < bars.Length; i++)
            {
                decimal weight = weighted ? bars[i].Volume : 1m;
                numerator += bars[i].Close * weight;
                denominator += weight;
            }

            return numerator / denominator;
        }

        return new View(Mean(week), Mean(4 * week), Mean(12 * week), bars[^1].Close,
            bars.TakeLast(2 * week).Min(b => b.Low));
    }

    public static Ticket? Size(decimal ceiling, decimal stop)
    {
        if (stop <= 0m || ceiling <= stop)
        {
            return null;
        }

        // Include round-trip costs. Separately model an extra 3% of entry lost
        // on a gap with twice the fee. Neither estimate guarantees a maximum loss.
        decimal normal = ceiling - stop + 0.001m * (ceiling + stop);
        decimal stress = ceiling - stop + 0.03m * ceiling + 0.002m * (ceiling + stop);
        decimal units = Math.Min(300m / ceiling, Math.Min(10m / normal, 15m / stress));
        decimal qty = Math.Floor(units * 100_000_000m) / 100_000_000m;
        return qty >= 0.00001m ? new Ticket(qty, stop, ceiling) : null;
    }

    public static decimal Ratchet(decimal current, decimal low) => Math.Max(current, low);
}

internal sealed class Bucket(int minutes)
{
    private decimal _volume;
    private decimal _low = decimal.MaxValue;
    private int _count;

    public Candle? Add(Candle bar)
    {
        _volume += bar.Volume;
        _low = Math.Min(_low, bar.Low);
        if (++_count * minutes < 360)
        {
            return null;
        }

        var sample = new Candle(_low, bar.Close, _volume);
        _low = decimal.MaxValue;
        _volume = _count = 0;
        return sample;
    }
}
