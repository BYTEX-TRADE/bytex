namespace Astrorehan.DominanceGamma;

/// <summary>The last hourly closes and daily turnovers of one series. Hours and days count from 1970, and an hour is named after its end.</summary>
public sealed class PriceHistory(string symbol, DominanceGammaConfig config)
{
    // Two days more than the windows need, because they end at midnight and the decision comes later.
    private readonly double[] _closes = new double[config.FitHours + 49];
    private readonly int[] _hours = new int[config.FitHours + 49];
    private readonly double[] _turnovers = new double[config.TurnoverDays + 2];
    private readonly int[] _days = new int[config.TurnoverDays + 2];

    public string Symbol { get; } = symbol;

    public int LastHour { get; private set; }

    public void Add(int endHour, double close, double turnover)
    {
        int slot = endHour % _hours.Length;
        _hours[slot] = endHour;
        _closes[slot] = close;
        LastHour = endHour;

        // The hour that ends at midnight belongs to the day before.
        int day = (endHour - 1) / 24;
        slot = day % _days.Length;
        if (_days[slot] != day)
        {
            _days[slot] = day;
            _turnovers[slot] = 0d;
        }

        _turnovers[slot] += turnover;
    }

    /// <summary>Close over previous close, or none when either hour is missing.</summary>
    public double? Growth(int endHour) =>
        _hours[endHour % _hours.Length] == endHour && _hours[(endHour - 1) % _hours.Length] == endHour - 1
            ? _closes[endHour % _hours.Length] / _closes[(endHour - 1) % _hours.Length]
            : null;

    /// <summary>Average daily turnover over the days up to and including <paramref name="lastDay"/>, or none when too few of them traded.</summary>
    public double? Turnover(int lastDay, int days, int needed)
    {
        double sum = 0d;
        int found = 0;
        for (int day = lastDay - days + 1; day <= lastDay; day++)
        {
            if (_days[day % _days.Length] == day)
            {
                sum += _turnovers[day % _days.Length];
                found++;
            }
        }

        return found >= needed ? sum / found : null;
    }
}
